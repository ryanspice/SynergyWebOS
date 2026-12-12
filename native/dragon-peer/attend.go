package main

import (
	"bufio"
	"context"
	"errors"
	"fmt"
	"net"
	"os"
	"strings"
	"time"
)

// Ping can omit a newly added participant. Only a positive report for this
// exact device and the primary's active profile is membership evidence.
type membership struct {
	reported, joined, sameActive bool
}

func profileState(data []byte, name string) (membership, error) {
	var result membership
	f, err := parse(data, 3, 5, 7)
	if err != nil {
		return result, err
	}
	h, err := parse(f.get(1), 2)
	if err != nil || h.num(1) != 1 {
		return result, errors.New("unexpected peer hello")
	}
	primary, err := parse(f.get(6), 1)
	if err != nil {
		return result, err
	}
	active := primary.str(2)
	for _, record := range f[7] {
		p, err := parse(record.data)
		if err != nil || record.wire != 2 {
			return membership{}, malformed
		}
		if !validName(p.str(1)) || !strings.EqualFold(p.str(1), name) {
			continue
		}
		if result.reported {
			return membership{}, malformed
		}
		result.reported = true
		profiles, err := parse(p.get(2), 1)
		if err != nil {
			return membership{}, err
		}
		for _, item := range profiles[1] {
			joined, err := parse(item.data)
			if err != nil || item.wire != 2 || joined.str(1) == "" {
				return membership{}, malformed
			}
			if joined.str(1) == active {
				result.joined = true
			}
		}
		result.sameActive = result.joined && profiles.str(2) == active
	}
	return result, nil
}

func checkMember(ctx context.Context, remote *endpoint, name string) (membership, error) {
	b, err := remote.unary(ctx, peerAPI+"Ping", packet(nil).data(1, hello()).text(2, name))
	if err != nil {
		return membership{}, err
	}
	defer clear(b)
	return profileState(b, name)
}

// An active profile can change during a session. A positive match against
// some other profile is insufficient even when both machines have moved.
func checkActive(ctx context.Context, remote *endpoint, name, profile, feed string) (membership, error) {
	b, err := remote.unary(ctx, peerAPI+"Ping", packet(nil).data(1, hello()).text(2, name))
	if err != nil {
		return membership{}, err
	}
	defer clear(b)
	if err := verifySource(b, profile, feed); err != nil {
		return membership{}, err
	}
	return profileState(b, name)
}

func verifySource(b []byte, profile, feed string) error {
	f, err := parse(b, 3, 5, 7)
	if err != nil {
		return err
	}
	p, err := parse(f.get(6), 1)
	if err != nil || profile == "" || p.str(2) != profile {
		return errors.New("unexpected active profile")
	}
	lineage, err := parse(f.get(2), 3)
	if err != nil || feed == "" || lineage.num(2) != 1 || lineage.str(1) != feed {
		return errors.New("unexpected primary feed")
	}
	return nil
}

// The comparison is visible only to an operator at an interactive terminal.
// No codes, keys, certificate bytes or server-provided error details in receipts.
func attended(e *endpoint, c cluster, name string, slot *os.File) error {
	for _, file := range []*os.File{os.Stdin, os.Stdout} {
		info, err := file.Stat()
		if err != nil || info.Mode()&os.ModeCharDevice == 0 {
			return errors.New("pairing requires an interactive terminal")
		}
	}
	host, _, _ := net.SplitHostPort(e.addr)
	if host == e.local.String() {
		return errors.New("a new participant requires a distinct source address")
	}
	a, err := newDeviceAttempt(name, e.local)
	if err != nil {
		return err
	}
	a.slot = slot
	ctx, cancel := context.WithTimeout(context.Background(), 120*time.Second)
	defer cancel()
	fmt.Println("Requesting native enrollment for", name, "with", c.host)
	remote, err := a.join(ctx, e, c, func(ctx context.Context, code string) bool {
		fmt.Println("Compare with Dragon on the primary. Keep the code on the devices.")
		fmt.Println("Verification code:", code)
		fmt.Println("Only if both codes match, choose Codes match on the primary and type MATCH here. Enter cancels.")
		answer := make(chan bool, 1)
		go func() {
			line, err := bufio.NewReader(os.Stdin).ReadString('\n')
			answer <- err == nil && strings.TrimSpace(line) == "MATCH"
		}()
		select {
		case ok := <-answer:
			return ok
		case <-ctx.Done():
			return false
		}
	})
	if err != nil {
		return err
	}
	fmt.Println("Both issued certificates verified locally. Checking authenticated peer access.")
	if slot == nil {
		fmt.Println("This test does not retain its keys. The primary may retain the test member.")
	}
	return reportMember(remote, name)
}

func reportMember(remote *endpoint, name string) error {
	defer remote.transport.CloseIdleConnections()
	check, stop := context.WithTimeout(context.Background(), 8*time.Second)
	defer stop()
	m, err := checkMember(check, remote, name)
	if err != nil {
		return err
	}
	fmt.Println("Native peer Ping accepted.")
	if !m.reported {
		fmt.Println("Membership not yet reported by the primary.")
	} else {
		fmt.Printf("Membership evidence: joined_primary_profile=%t same_active_profile=%t\n", m.joined, m.sameActive)
	}
	return nil
}
