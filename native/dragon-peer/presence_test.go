package main

import (
	"context"
	"crypto/tls"
	"crypto/x509"
	"net/http/httptest"
	"net/netip"
	"testing"
	"time"
)

func TestPresence(t *testing.T) {
	data := packet(nil).data(6, packet(nil).text(2, "active")).data(2, packet(nil).text(1, "feed").number(2, 1))
	if verifySource(data, "active", "feed") != nil || verifySource(data, "other", "feed") == nil || verifySource(data, "active", "other") == nil {
		t.Fatal("profile or feed switch")
	}
	rootKey, caKey, pcKey, tvKey := key(t), key(t), key(t), key(t)
	root := issue(t, rootKey, nil, rootKey, 0)
	ca := issue(t, caKey, root, rootKey, 0)
	pc := issue(t, pcKey, ca, caKey, x509.ExtKeyUsageClientAuth)
	tv := issue(t, tvKey, ca, caKey, x509.ExtKeyUsageServerAuth)
	roots := x509.NewCertPool()
	roots.AddCert(root)
	m := &memberTLS{roots: roots, server: tls.Certificate{Certificate: [][]byte{tv.Raw, ca.Raw}, PrivateKey: tvKey, Leaf: tv}}
	p := &pingResponder{primary: cluster{"pc", "active"}, feed: "feed"}
	s := httptest.NewUnstartedServer(p)
	s.EnableHTTP2 = true
	s.TLS = presenceTLS(&endpoint{member: m}, netip.MustParseAddr("127.0.0.1"), p)
	s.StartTLS()
	defer s.Close()
	cfg := &tls.Config{RootCAs: roots, Certificates: []tls.Certificate{{Certificate: [][]byte{pc.Raw, ca.Raw}, PrivateKey: pcKey}}}
	e := &endpoint{transport: makeTransport(cfg), addr: s.Listener.Addr().String()}
	defer e.transport.CloseIdleConnections()
	ctx, cancel := context.WithTimeout(context.Background(), 6*time.Second)
	defer cancel()
	for _, tc := range []struct {
		method, name, feed string
		pass               bool
	}{
		{"Ping", "pc", "feed", true}, {"Ping", "other", "feed", false}, {"Ping", "pc", "other", false}, {"SubmitChange", "pc", "feed", false},
	} {
		b, err := e.unary(ctx, peerAPI+tc.method, packet(nil).data(1, hello()).text(2, tc.name).data(3, packet(nil).text(1, tc.feed).number(2, 1)))
		if (err == nil) != tc.pass {
			t.Fatal("presence access", tc, err)
		}
		if tc.pass {
			f, err := parse(b)
			pr, _ := parse(f.get(6))
			if err != nil || pr.str(2) != "active" || len(f[4]) != 0 {
				t.Fatal("unearned state")
			}
		}
	}
	if p.calls.Load() != 1 || p.refused.Load() != 3 {
		t.Fatal("presence counters")
	}
}
