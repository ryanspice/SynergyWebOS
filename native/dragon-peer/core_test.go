package main

import (
	"context"
	"crypto/tls"
	"crypto/x509"
	"net"
	"os"
	"runtime"
	"strings"
	"testing"
	"time"
)

func TestCoreRegistration(t *testing.T) {
	tv := registration{host: true, placed: true, width: 200, height: 110}
	display, err := displayRequest("fixture-tv", "feed", tv)
	if err != nil {
		t.Fatal(err)
	}
	msg, _ := parse(display)
	changeSet, _ := parse(msg.get(3))
	screens, _ := parse(changeSet.get(3))
	row, _ := parse(screens.get(2))
	if len(changeSet) != 1 || msg.str(1) != "fixture-tv" || screens.str(1) != msg.str(1) || row.str(1) != msg.str(1) || row.num(3) != 1920 || row.num(4) != 1080 || row.num(6) != 1 || len(row[7])+len(row[8]) != 0 {
		t.Fatal("unscoped display change")
	}
	tv.display = true
	if _, err := displayRequest("fixture-tv", "feed", tv); err == nil {
		t.Fatal("would replace existing display")
	}
	bounds := packet(nil).text(1, "fixture-tv").number(4, 200).number(5, 112)
	snapshot := packet(nil).data(5, bounds).data(7, screens.get(2))
	actual, err := ownRegistration(snapshot, "fixture-tv")
	if err != nil || !actual.displayMatches || actual.width != 200 || actual.height != 112 {
		t.Fatal("surface and layout dimensions confused")
	}
	hello := []byte("Synergy\x00\x01\x00\x08")
	if string(inputHeader(actual, hello)) != "\x07\x80\x04\x38\x00\x00\x00\x0bSynergy\x00\x01\x00\x08" {
		t.Fatal("local input framing")
	}
	multi, err := ownRegistration(snapshot.data(7, screens.get(2)), "fixture-tv")
	if err != nil || inputHeader(multi, hello) != nil || inputHeader(tv, hello) != nil {
		t.Fatal("accepted missing or ambiguous TV surface")
	}
	r := registration{host: true, screen: true, placed: true}
	pin := strings.Repeat("ba", 32)
	req, err := registrationRequest("fixture-tv", "feed", pin, r)
	if err != nil {
		t.Fatal(err)
	}
	f, _ := parse(req)
	op, _ := parse(f.get(3))
	change, _ := parse(op.get(5))
	if len(f) != 3 || len(op) != 1 || len(change) != 2 || f.str(1) != "fixture-tv" || f.str(2) != "feed" || change.str(1) != "fixture-tv" || change.str(2) != pin {
		t.Fatal("unscoped change")
	}
	r.fingerprint = true
	if _, err = registrationRequest("fixture-tv", "feed", pin, r); err == nil {
		t.Fatal("overwrite")
	}
	if runtime.GOOS != "linux" {
		return
	}
	file, err := os.CreateTemp(t.TempDir(), "tv")
	if err != nil {
		t.Fatal(err)
	}
	defer file.Close()
	c := cluster{"pc", "profile"}
	own, err := coreKey(file, true, "fixture-tv", c)
	if err != nil {
		t.Fatal(err)
	}
	for _, profile := range []string{"other", "profile"} {
		f, err := os.Open(file.Name())
		if err != nil {
			t.Fatal(err)
		}
		restored, err := coreKey(f, false, "fixture-tv", cluster{"pc", profile})
		f.Close()
		if (err == nil) != (profile == "profile") || (err == nil && !restored.Leaf.Equal(own.Leaf)) {
			t.Fatal("incorrect profile binding")
		}
	}
	for _, version := range []uint16{tls.VersionTLS12, tls.VersionTLS13} {
		for _, match := range []bool{true, false} {
			k := key(t)
			cert := issue(t, k, nil, k, x509.ExtKeyUsageServerAuth)
			s, err := tls.Listen("tcp4", "127.0.0.1:0", &tls.Config{MinVersion: version, MaxVersion: version, Certificates: []tls.Certificate{{Certificate: [][]byte{cert.Raw}, PrivateKey: k}}, ClientAuth: tls.RequireAnyClientCert})
			if err != nil {
				t.Fatal(err)
			}
			got := make(chan bool, 1)
			go func(l net.Listener) {
				conn, err := l.Accept()
				if err != nil {
					got <- false
					return
				}
				defer conn.Close()
				conn.SetDeadline(time.Now().Add(4 * time.Second))
				tc := conn.(*tls.Conn)
				_ = tc.Handshake()
				peers := tc.ConnectionState().PeerCertificates
				got <- len(peers) == 1 && peers[0].Equal(own.Leaf)
			}(s)
			expected := coreFingerprint(cert)
			if !match {
				expected = pin
			}
			conn, err := coreDial(context.Background(), s.Addr().String(), own, expected)
			if conn != nil {
				conn.Close()
			}
			s.Close()
			if (<-got) != match || (err == nil) != match {
				t.Fatal("pin verification or presentation", version, err)
			}
		}
	}
}
