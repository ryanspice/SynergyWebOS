package main

import (
	"bytes"
	"context"
	"crypto/ecdsa"
	"crypto/elliptic"
	"crypto/rand"
	"crypto/tls"
	"crypto/x509"
	"crypto/x509/pkix"
	"encoding/hex"
	"encoding/pem"
	"io"
	"math/big"
	"net"
	"net/http"
	"net/http/httptest"
	"net/netip"
	"testing"
	"time"
)

type fixtureStream struct{ in, out []packet }

type terminalStream struct {
	*fixtureStream
	status error
}

func (s terminalStream) send(b packet) error {
	f, err := parse(b)
	if err != nil {
		return err
	}
	if f.num(2) == 3 {
		return io.ErrClosedPipe
	}
	return s.fixtureStream.send(b)
}
func (s terminalStream) read() ([]byte, error) {
	if len(s.in) == 0 {
		return nil, s.status
	}
	return s.fixtureStream.read()
}

func (s *fixtureStream) send(b packet) error { s.out = append(s.out, b); return nil }
func (s *fixtureStream) read() ([]byte, error) {
	if len(s.in) == 0 {
		return nil, io.EOF
	}
	b := s.in[0]
	s.in = s.in[1:]
	return b, nil
}
func issue(t *testing.T, key *ecdsa.PrivateKey, parent *x509.Certificate, signer *ecdsa.PrivateKey, usage x509.ExtKeyUsage) *x509.Certificate {
	t.Helper()
	n, err := rand.Int(rand.Reader, big.NewInt(1000000000))
	if err != nil {
		t.Fatal(err)
	}
	tpl := &x509.Certificate{SerialNumber: n, NotBefore: time.Now().Add(-time.Minute), NotAfter: time.Now().Add(time.Hour), BasicConstraintsValid: true,
		Subject: pkix.Name{CommonName: "fixture-tv"}, KeyUsage: x509.KeyUsageDigitalSignature}
	if usage == x509.ExtKeyUsageAny {
		tpl.IsCA = true
		tpl.KeyUsage |= x509.KeyUsageCertSign
	} else {
		tpl.ExtKeyUsage = []x509.ExtKeyUsage{usage}
		tpl.IPAddresses = []net.IP{net.ParseIP("127.0.0.1")}
	}
	if parent == nil {
		parent = tpl
	}
	der, err := x509.CreateCertificate(rand.Reader, tpl, parent, &key.PublicKey, signer)
	if err != nil {
		t.Fatal(err)
	}
	cert, err := x509.ParseCertificate(der)
	if err != nil {
		t.Fatal(err)
	}
	return cert
}
func key(t *testing.T) *ecdsa.PrivateKey {
	k, err := ecdsa.GenerateKey(elliptic.P256(), rand.Reader)
	if err != nil {
		t.Fatal(err)
	}
	return k
}
func TestApproval(t *testing.T) {
	rootKey, caKey, hostKey := key(t), key(t), key(t)
	root := issue(t, rootKey, nil, rootKey, 0)
	ca := issue(t, caKey, root, rootKey, 0)
	leaf := issue(t, hostKey, ca, caKey, x509.ExtKeyUsageServerAuth)
	e := &endpoint{addr: "127.0.0.1:24801", leaf: leaf}
	a, err := newAttempt("tv-fixture")
	if err != nil {
		t.Fatal(err)
	}
	reqs, err := parse(a.requests)
	if err != nil {
		t.Fatal(err)
	}
	var der []byte
	for i := uint64(1); i <= 2; i++ {
		b, _ := pem.Decode(reqs.get(i))
		if b == nil {
			t.Fatal("CSR")
		}
		csr, err := x509.ParseCertificateRequest(b.Bytes)
		if err != nil || csr.CheckSignature() != nil {
			t.Fatal("CSR signature")
		}
		der = append(der, csr.RawSubjectPublicKeyInfo...)
	}
	if !bytes.Equal(digest("", der), a.proof[:]) {
		t.Fatal("requests not bound")
	}
	var bundle packet
	for i, cert := range []*x509.Certificate{issue(t, a.client, ca, caKey, x509.ExtKeyUsageClientAuth), issue(t, a.server, ca, caKey, x509.ExtKeyUsageServerAuth), ca, root} {
		bundle = bundle.data(uint64(i+1), pem.EncodeToMemory(&pem.Block{Type: "CERTIFICATE", Bytes: cert.Raw}))
	}
	id := e.fingerprint()
	nonce := bytes.Repeat([]byte{42}, 32)
	intro := packet(nil).data(1, hello()).text(3, "primary").text(5, hex.EncodeToString(id[:])).data(7, commit(nonce, id[:]))
	oldHello := packet(nil).number(1, 1).text(2, "unrelated")
	noCode := packet(nil).data(1, oldHello).text(5, hex.EncodeToString(id[:])).data(7, commit(nonce, id[:]))
	noCommit := packet(nil).data(1, hello()).text(5, hex.EncodeToString(id[:]))
	reveal := packet(nil).number(2, 5).data(8, nonce)
	accept := packet(nil).number(2, 2)
	finish := packet(nil).number(2, 4).data(6, bundle)
	t.Run("primary closes after issuance", func(t *testing.T) {
		for _, status := range []error{io.EOF, io.ErrUnexpectedEOF} {
			s := terminalStream{&fixtureStream{in: []packet{intro, reveal, accept, finish}}, status}
			peer, err := a.exchange(context.Background(), e, cluster{"primary", "fixture"}, s, func(context.Context, string) bool { return true })
			if (err == nil) != (status == io.EOF) {
				t.Fatal("incorrect terminal status", err)
			}
			if peer != nil {
				peer.transport.CloseIdleConnections()
			}
		}
	})
	for _, tc := range []struct {
		name        string
		flow        []packet
		allow, pass bool
		want        int
	}{
		{"approved", []packet{intro, reveal, accept, finish}, true, true, 4},
		{"cancelled", []packet{intro, reveal, accept, finish}, false, false, 3},
		{"no code comparison", []packet{noCode, reveal, accept, finish}, true, false, 0},
		{"no commitment", []packet{noCommit, reveal, accept, finish}, true, false, 0},
		{"declined", []packet{intro, reveal, packet(nil).number(2, 3)}, true, false, 2},
		{"missing comparison", []packet{intro, accept, finish}, true, false, 1},
		{"bad primary", []packet{packet(nil).data(1, hello()).text(5, "bad")}, true, false, 0},
		{"wrong nonce", []packet{intro, packet(nil).number(2, 5).data(8, make([]byte, 32))}, true, false, 1},
		{"no final chain", []packet{intro, reveal, accept, packet(nil).number(2, 4)}, true, false, 3},
		{"replay", []packet{intro, reveal, reveal}, true, false, 2},
		{"unexpected final", []packet{intro, reveal, accept, finish, finish}, true, false, 4},
	} {
		t.Run(tc.name, func(t *testing.T) {
			s := &fixtureStream{in: tc.flow}
			peer, err := a.exchange(context.Background(), e, cluster{"primary", "fixture"}, s, func(_ context.Context, code string) bool {
				if len(code) != 6 || code != matchCode(id[:], a.proof[:], nonce, a.nonce[:]) {
					t.Fatal("comparison is not symmetric")
				}
				return tc.allow
			})
			if (err == nil) != tc.pass || (peer != nil) != tc.pass || len(s.out) != tc.want {
				t.Fatal(err, len(s.out))
			}
			for i, b := range s.out {
				f, err := parse(b)
				if err != nil {
					t.Fatal(err)
				}
				if (len(f[6]) > 0) != (tc.allow && i == 2) {
					t.Fatal("incorrect CSR release")
				}
				if i == 1 && f.num(2) != 1 {
					t.Fatal("waiting step missing")
				}
				if !tc.allow && i == 2 && f.num(2) != 5 {
					t.Fatal("decline missing")
				}
			}
		})
	}
	another, err := newAttempt("another")
	if err != nil {
		t.Fatal(err)
	}
	if _, err = another.authorize(bundle, e); err == nil {
		t.Fatal("cross-identity certificate accepted")
	}
}

func TestHello(t *testing.T) {
	f, err := parse(step(0))
	if err != nil {
		t.Fatal(err)
	}
	h, err := parse(f.get(1), 2)
	if err != nil || h.num(1) != 1 || h.str(2) != "join-code-digits" {
		t.Fatal("missing comparison capability")
	}
	h, err = parse(packet(nil).number(1, 1).text(2, "other").text(2, "join-code-digits"), 2)
	if err != nil || !supportsComparison(h) {
		t.Fatal("multiple capabilities")
	}
}

func TestTransport(t *testing.T) {
	srv := httptest.NewUnstartedServer(http.HandlerFunc(func(w http.ResponseWriter, r *http.Request) {
		if r.ProtoMajor != 2 || r.Method != "POST" {
			t.Error("expected HTTP/2 POST")
		}
		w.Header().Set("Content-Type", "application/grpc")
		w.Header().Set("Trailer", "Grpc-Status")
		w.Header().Add("Trailer", "Grpc-Message")
		w.WriteHeader(200)
		w.(http.Flusher).Flush()
		code := "0"
		switch r.URL.Path {
		case bootstrap + "GetClusterInfo":
			in, _ := io.ReadAll(r.Body)
			if !bytes.Equal(in, frame(nil)) {
				t.Error("discovery request")
			}
			b := frame(packet(nil).number(1, 1).text(2, "primary").text(3, "test").text(4, "primary"))
			for _, v := range b {
				w.Write([]byte{v})
				w.(http.Flusher).Flush()
			}
		case bootstrap + "EnrollNetworkStream":
			for i := 0; i < 2; i++ {
				var buf [7]byte
				if _, err := io.ReadFull(r.Body, buf[:]); err != nil {
					return
				}
				w.Write(buf[:])
				w.(http.Flusher).Flush()
			}
		default:
			code = "7"
		}
		w.Header().Set("Grpc-Status", code)
		w.Header().Set("Grpc-Message", "fixture detail")
	}))
	srv.EnableHTTP2 = true
	ctx, cancel := context.WithTimeout(context.Background(), 4*time.Second)
	defer cancel()
	// httptest's default certificate is a CA. Supply an ordinary server leaf.
	rootKey, leafKey := key(t), key(t)
	root := issue(t, rootKey, nil, rootKey, 0)
	cert := issue(t, leafKey, root, rootKey, x509.ExtKeyUsageServerAuth)
	srv.TLS = &tls.Config{Certificates: []tls.Certificate{{Certificate: [][]byte{cert.Raw}, PrivateKey: leafKey}}}
	srv.StartTLS()
	defer srv.Close()
	e, err := discover(ctx, srv.Listener.Addr().String())
	if err != nil {
		t.Fatal(err)
	}
	defer e.transport.CloseIdleConnections()
	if _, err = e.primary(ctx); err != nil {
		t.Fatal(err)
	}
	if _, err = checkMember(ctx, e, "test"); err == nil {
		t.Fatal("unexpected status success")
	}
	s, err := e.open(ctx, bootstrap+"EnrollNetworkStream", stepTest(1), true)
	if err != nil {
		t.Fatal(err)
	}
	defer s.close()
	if _, err = s.read(); err != nil {
		t.Fatal(err)
	}
	if err = s.send(stepTest(2)); err != nil {
		t.Fatal(err)
	}
	if _, err = s.read(); err != nil {
		t.Fatal(err)
	}
	if _, err = s.read(); err != io.EOF {
		t.Fatal(err)
	}
}
func TestProfileState(t *testing.T) {
	profile := func(id, active string) packet {
		return packet(nil).data(1, packet(nil).text(1, id)).text(2, active)
	}
	peer := func(name, id, active string) packet {
		return packet(nil).text(1, name).data(2, profile(id, active))
	}
	for _, tc := range []struct {
		name   string
		report packet
		want   membership
	}{
		{"no report", nil, membership{}},
		{"different device", peer("other", "work", "work"), membership{}},
		{"different profile", peer("tv", "home", "home"), membership{true, false, false}},
		{"inactive", peer("TV", "work", "other"), membership{true, true, false}},
		{"matching", peer("tv", "work", "work"), membership{true, true, true}},
	} {
		p := packet(nil).data(1, hello()).data(6, profile("work", "work"))
		if tc.report != nil {
			p = p.data(7, tc.report)
		}
		got, err := profileState(p, "tv")
		if err != nil || got != tc.want {
			t.Fatalf("%s: %+v, %v", tc.name, got, err)
		}
		if tc.want.reported {
			if _, err := profileState(p.data(7, tc.report), "tv"); err == nil {
				t.Fatal("accepted duplicate report")
			}
		}
	}
}
func stepTest(v uint64) packet { return packet(nil).number(2, v) }

func TestBounds(t *testing.T) {
	if validateNames("PRIMARY", "primary", "test-tv") != nil || validateNames("primary", "", "") != nil {
		t.Fatal("rejected expected participants")
	}
	for _, names := range [][2]string{{"other", "test-tv"}, {"primary", "PRIMARY"}, {"primary", "bad/name"}, {"primåry", "test-tv"}} {
		if validateNames("primary", names[0], names[1]) == nil {
			t.Fatal("unexpected peer names accepted")
		}
	}
	for _, p := range []packet{{0}, {8, 128}, {10, 127}, {8, 0, 8, 1}, {10, 5, 6}, {11}, make([]byte, maxRecord+1)} {
		if _, err := parse(p); err == nil {
			t.Fatal("accepted malformed message")
		}
	}
	for _, ip := range []string{"example.org", "224.0.0.1", "2001:db8::1", "8.8.8.8"} {
		if a, err := private(ip); err == nil || a != (netip.Addr{}) {
			t.Fatal("accepted non-LAN address")
		}
	}
}
