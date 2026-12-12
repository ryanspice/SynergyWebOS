package main

import (
	"context"
	"crypto/tls"
	"encoding/binary"
	"errors"
	"fmt"
	"io"
	"log"
	"net"
	"net/http"
	"net/netip"
	"strings"
	"sync/atomic"
	"time"
)

// A paired primary can query this device's presence only. There are no
// remote controls, input subscriptions, profile writes or general RPC proxy.
type primaryOnly struct {
	net.Listener
	ip netip.Addr
}

func (l primaryOnly) Accept() (net.Conn, error) {
	for {
		c, err := l.Listener.Accept()
		if err != nil {
			return nil, err
		}
		if tcp, ok := c.RemoteAddr().(*net.TCPAddr); ok && tcp.AddrPort().Addr().Unmap() == l.ip {
			return c, nil
		}
		c.Close()
	}
}

type pingResponder struct {
	primary cluster
	feed    string
	calls   atomic.Uint32
	refused atomic.Uint32
}

func (p *pingResponder) ServeHTTP(w http.ResponseWriter, r *http.Request) {
	w.Header().Set("Content-Type", "application/grpc")
	reject := func(code string) { p.refused.Add(1); w.Header().Set("Grpc-Status", code); w.WriteHeader(http.StatusOK) }
	if r.TLS == nil || len(r.TLS.VerifiedChains) == 0 || r.ProtoMajor != 2 || r.Method != "POST" || r.URL.Path != peerAPI+"Ping" || r.URL.RawQuery != "" || r.Header.Get("Content-Type") != "application/grpc" {
		reject("12")
		return
	}
	var hdr [5]byte
	body := http.MaxBytesReader(w, r.Body, 16384)
	if _, err := io.ReadFull(body, hdr[:]); err != nil || binary.BigEndian.Uint32(hdr[1:]) > 16384-5 {
		reject("3")
		return
	}
	b, err := readRecord(hdr, body)
	if err != nil {
		reject("3")
		return
	}
	defer clear(b)
	if n, err := body.Read(hdr[:1]); n != 0 || err != io.EOF {
		reject("3")
		return
	}
	req, err := parse(b)
	if err != nil || !strings.EqualFold(req.str(2), p.primary.host) {
		reject("7")
		return
	}
	h, err := parse(req.get(1), 2)
	if err != nil || h.num(1) != 1 {
		reject("9")
		return
	}
	if len(req[3]) > 0 {
		from, err := parse(req.get(3), 3)
		if err != nil || from.str(1) != p.feed || from.num(2) != 1 {
			reject("9")
			return
		}
	}
	profile := packet(nil).data(1, packet(nil).text(1, p.primary.id)).text(2, p.primary.id)
	// Report only our own membership and feed. No replica position or running
	// input Core is claimed by this management-only process.
	answer := packet(nil).data(1, hello()).data(2, packet(nil).text(1, p.feed)).data(6, profile)
	w.Header().Set("Trailer", "Grpc-Status")
	if _, err := w.Write(frame(answer)); err != nil {
		return
	}
	w.Header().Set("Grpc-Status", "0")
	p.calls.Add(1)
}

func presenceTLS(e *endpoint, pc netip.Addr, p *pingResponder) *tls.Config {
	return &tls.Config{MinVersion: tls.VersionTLS12, NextProtos: []string{"h2"}, ClientAuth: tls.RequireAndVerifyClientCert,
		ClientCAs: e.member.roots, Certificates: []tls.Certificate{e.member.server}, SessionTicketsDisabled: true,
		VerifyConnection: func(s tls.ConnectionState) error {
			if s.NegotiatedProtocol != "h2" || len(s.VerifiedChains) == 0 || len(s.PeerCertificates) == 0 || s.PeerCertificates[0].IsCA || s.PeerCertificates[0].VerifyHostname(pc.String()) != nil {
				p.refused.Add(1)
				return badIdentity
			}
			return nil
		}}
}

func servePresence(ctx context.Context, e *endpoint, c cluster, name, feed string, d time.Duration, input *inputCheck) error {
	ip, _, err := net.SplitHostPort(e.addr)
	if err != nil {
		return badIdentity
	}
	pc, err := private(ip)
	if err != nil || pc == e.local || e.member == nil || e.member.server.Leaf.VerifyHostname(e.local.String()) != nil || !strings.EqualFold(e.member.server.Leaf.Subject.CommonName, name) {
		return errors.New("invalid TV listener identity")
	}
	l, err := net.Listen("tcp4", net.JoinHostPort(e.local.String(), "24801"))
	if err != nil {
		return errors.New("TV presence port unavailable")
	}
	defer l.Close()
	p := &pingResponder{primary: c, feed: feed}
	server := &http.Server{Handler: p, ReadHeaderTimeout: 4 * time.Second, ReadTimeout: 6 * time.Second, WriteTimeout: 6 * time.Second, IdleTimeout: 30 * time.Second, MaxHeaderBytes: 8192, ErrorLog: log.New(io.Discard, "", 0), TLSConfig: presenceTLS(e, pc, p)}
	defer server.Close()
	stopped := make(chan error, 1)
	go func() { stopped <- server.ServeTLS(primaryOnly{l, pc}, "", "") }()
	fmt.Println("TV presence started. Only authenticated primary Ping is enabled.")
	beat := time.NewTicker(5 * time.Second)
	defer beat.Stop()
	end := time.NewTimer(d)
	defer end.Stop()
	ctx, stopSession := context.WithCancel(ctx)
	defer stopSession()
	var sessionDone chan error
	defer func() { fmt.Printf("TV presence stopped: accepted=%d rejected=%d\n", p.calls.Load(), p.refused.Load()) }()
	for {
		select {
		case err := <-sessionDone:
			return err
		case <-ctx.Done():
			return ctx.Err()
		case <-end.C:
			if input != nil && sessionDone == nil {
				return errors.New("missing reciprocal TV presence")
			}
			return nil
		case <-stopped:
			return errors.New("TV presence listener stopped")
		case <-beat.C:
			check, cancel := context.WithTimeout(ctx, 4*time.Second)
			m, err := checkActive(check, e, name, c.id, feed)
			cancel()
			if err != nil {
				return err
			}
			fmt.Printf("TV presence: incoming=%d rejected=%d reported=%t joined=%t active=%t\n", p.calls.Load(), p.refused.Load(), m.reported, m.joined, m.sameActive)
			if m.reported && !m.sameActive {
				return errors.New("unexpected TV profile change")
			}
			if sessionDone != nil && !m.sameActive {
				return errors.New("missing TV profile confirmation")
			}
			if input != nil && sessionDone == nil && p.calls.Load() > 0 && m.sameActive {
				if input.session {
					sessionDone = make(chan error, 1)
					go func() { sessionDone <- input.check(ctx, e, c, name, feed) }()
					continue
				}
				check, stop := context.WithTimeout(ctx, 16*time.Second)
				defer stop()
				return input.check(check, e, c, name, feed)
			}
		}
	}
}
