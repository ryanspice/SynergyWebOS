package main

import (
	"context"
	"crypto/sha256"
	"errors"
	"fmt"
	"sort"
	"strings"
	"time"
)

// Keep only flags about this device. Settings and other members' rows are
// never logged, cached, replayed or applied to the system.
type registration struct {
	surfaceWidth, surfaceHeight                  uint64
	displayCount                                 int
	otherGeometry                                [32]byte
	displayMatches                               bool
	left, top                                    int64
	width, height                                uint64
	primaryPin                                   string
	host, screen, fingerprint, display, approval bool
	addressed, placed                            bool
	approvalState                                string
	pin                                          string
}

func ownRegistration(b []byte, name string) (registration, error) {
	var out registration
	if !validName(name) {
		return out, malformed
	}
	f, err := parse(b, 2, 3, 4, 5, 6, 7, 8, 9, 11)
	if err != nil {
		return out, err
	}
	for _, target := range []struct {
		field uint64
		flag  *bool
	}{
		{4, &out.host}, {5, &out.screen}, {6, &out.fingerprint}, {7, &out.display}, {9, &out.approval},
	} {
		for _, row := range f[target.field] {
			if row.wire != 2 {
				return registration{}, malformed
			}
			r, err := parse(row.data)
			if err != nil || len(r.get(1)) == 0 {
				return registration{}, malformed
			}
			if !strings.EqualFold(r.str(1), name) {
				continue
			}
			if *target.flag && target.field != 7 {
				return registration{}, malformed
			}
			if target.field == 6 && len(r.get(2)) == 0 {
				continue
			}
			*target.flag = true
			switch target.field {
			case 4:
				out.addressed = r.str(5) != ""
			case 5:
				out.left, out.top = int64(int32(r.num(2))), int64(int32(r.num(3)))
				out.width, out.height = r.num(4), r.num(5)
				out.placed = r.num(4) > 0 && r.num(4) <= 32767 && r.num(5) > 0 && r.num(5) <= 32767
			case 6:
				out.pin = r.str(2)
			case 7:
				out.displayCount++
				out.surfaceWidth, out.surfaceHeight = r.num(3), r.num(4)
				out.displayMatches = out.displayCount == 1 && out.surfaceWidth == tvWidth && out.surfaceHeight == tvHeight && r.num(6) == 1
			case 9:
				out.approvalState = "unknown"
				switch state := strings.ToLower(r.str(2)); state {
				case "allow", "allowed", "always", "approved", "pending", "unapproved", "deny", "denied", "blocked", "trusted", "rejected", "ask", "accepted", "automatic", "required", "granted", "paired", "untrusted", "prompt", "manual", "auto":
					out.approvalState = state
				case "":
					out.approvalState = "empty"
				}
			}
		}
	}
	return out, nil
}

func primaryEdge(pc, tv registration) string {
	if !pc.placed || !tv.placed {
		return "unknown"
	}
	pcRight, pcBottom := pc.left+int64(pc.width), pc.top+int64(pc.height)
	tvRight, tvBottom := tv.left+int64(tv.width), tv.top+int64(tv.height)
	if tv.top < pcBottom && tvBottom > pc.top {
		if pcRight == tv.left {
			return "right"
		}
		if pc.left == tvRight {
			return "left"
		}
		if pcRight < tv.left {
			return "right_gap"
		}
		if pc.left > tvRight {
			return "left_gap"
		}
		return "overlap"
	}
	if tv.left < pcRight && tvRight > pc.left {
		if pcBottom == tv.top {
			return "bottom"
		}
		if pc.top == tvBottom {
			return "top"
		}
		if pcBottom < tv.top {
			return "bottom_gap"
		}
		if pc.top > tvBottom {
			return "top_gap"
		}
	}
	return "diagonal"
}

func readRegistration(ctx context.Context, e *endpoint, feedID, name string, primary ...string) (registration, error) {
	var none registration
	if feedID == "" || len(feedID) > 128 || !validName(name) {
		return none, malformed
	}
	s, err := e.open(ctx, peerAPI+"WatchChangeFeed", packet(nil).text(1, name).text(2, feedID).data(4, hello()), false)
	if err != nil {
		return none, err
	}
	defer s.close()
	b, err := s.read()
	if err != nil {
		return none, err
	}
	defer clear(b)
	event, err := parse(b)
	if err != nil || len(event) != 1 || len(event.get(1)) == 0 {
		return none, errors.New("unexpected Dragon feed handshake")
	}
	h, err := parse(event.get(1), 2)
	if err != nil || h.str(1) != feedID {
		return none, errors.New("unexpected Dragon feed identity")
	}
	b, err = s.read()
	if err != nil {
		return none, err
	}
	defer clear(b)
	event, err = parse(b)
	if err != nil || len(event) != 1 || len(event.get(2)) == 0 {
		return none, errors.New("missing initial Dragon profile snapshot")
	}
	tv, err := ownRegistration(event.get(2), name)
	if err != nil {
		return none, err
	}
	if len(primary) > 0 {
		pc, err := ownRegistration(event.get(2), primary[0])
		if err != nil {
			return none, err
		}
		tv.primaryPin = pc.pin
		fmt.Printf("TV position relative to primary: %s\n", primaryEdge(pc, tv))
		rows, err := parse(event.get(2), 2, 3, 4, 5, 6, 7, 8, 9, 11)
		if err != nil {
			return none, err
		}
		var records []string
		for _, k := range []uint64{5, 7} {
			for _, row := range rows[k] {
				screen, err := parse(row.data)
				if err != nil {
					return none, err
				}
				other := screen.str(1)
				if strings.EqualFold(other, name) {
					continue
				}
				records = append(records, string(packet(nil).data(k, row.data)))
			}
		}
		sort.Strings(records)
		tv.otherGeometry = sha256.Sum256([]byte(strings.Join(records, "")))
		fmt.Printf("Profile trust: screen_sized=%t primary_core_pin_present=%t\n", tv.placed, validPin(pc.pin))
	}
	return tv, nil
}

// ScreenRow describes the scaled card in the desktop editor. The TV's
// absolute input surface comes from DisplayRow, never those card dimensions.
const tvWidth, tvHeight = 1920, 1080

func displayRequest(name, feed string, r registration) (packet, error) {
	if !validName(name) || feed == "" || !r.host || !r.placed || r.display || r.width == 0 || r.height == 0 || r.width > 32767 || r.height > 32767 {
		return nil, errors.New("TV display registration refused locally")
	}
	row := packet(nil).text(1, name).number(2, 1).number(3, tvWidth).number(4, tvHeight).number(5, 100).number(6, 1).number(9, tvWidth).number(10, tvHeight)
	displays := packet(nil).text(1, name).data(2, row)
	return packet(nil).text(1, name).text(2, feed).data(3, packet(nil).data(3, displays)), nil
}

func reportProfile(e *endpoint, c cluster, name string, online time.Duration, input *inputCheck, display bool) error {
	defer e.transport.CloseIdleConnections()
	ctx, cancel := context.WithTimeout(context.Background(), 8*time.Second)
	defer cancel()
	ping, err := e.unary(ctx, peerAPI+"Ping", packet(nil).data(1, hello()).text(2, name))
	if err != nil {
		return err
	}
	defer clear(ping)
	fields, err := parse(ping, 3, 5, 7)
	if err != nil {
		return err
	}
	lineage, err := parse(fields.get(2), 3)
	if err != nil {
		return err
	}
	profiles, err := parse(fields.get(6), 1)
	if err != nil {
		return err
	}
	feed := lineage.str(1)
	if lineage.num(2) != 1 || feed == "" || profiles.str(2) != c.id {
		return errors.New("missing primary feed identity")
	}
	r, err := readRegistration(ctx, e, feed, name, c.host)
	if err != nil {
		return err
	}
	fmt.Printf("Profile records for TV: host=%t screen=%t display=%t core_fingerprint=%t approval_record=%t\n", r.host, r.screen, r.display, r.fingerprint, r.approval)
	if display {
		if !strings.EqualFold(e.member.client.Leaf.Subject.CommonName, name) || !r.fingerprint || !validPin(r.primaryPin) {
			return badIdentity
		}
		req, err := displayRequest(name, feed, r)
		if err != nil {
			return err
		}
		response, err := e.unary(ctx, peerAPI+"SubmitChange", req)
		if err != nil {
			return err
		}
		result, err := parse(response)
		if err != nil || len(result.get(1)) == 0 {
			return errors.New("missing TV display receipt")
		}
		after, err := readRegistration(ctx, e, feed, name, c.host)
		if err != nil {
			return err
		}
		fmt.Printf("TV display registration: matched=%t other_screen_and_display_rows_unchanged=%t\n", after.displayMatches, after.otherGeometry == r.otherGeometry)
		if !after.displayMatches || r.otherGeometry != after.otherGeometry || r.pin != after.pin || r.primaryPin != after.primaryPin {
			return errors.New("unexpected profile change")
		}
	}
	if online > 0 {
		if !r.host || !r.screen || profiles.str(2) != c.id {
			return errors.New("missing active TV registration")
		}
		cancel()
		return servePresence(context.Background(), e, c, name, feed, online, input)
	}
	return nil
}
