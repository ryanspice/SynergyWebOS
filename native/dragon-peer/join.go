package main

import (
	"bytes"
	"context"
	"crypto/ecdsa"
	"crypto/elliptic"
	"crypto/rand"
	"crypto/sha256"
	"crypto/subtle"
	"crypto/tls"
	"crypto/x509"
	"crypto/x509/pkix"
	"encoding/binary"
	"encoding/hex"
	"encoding/pem"
	"errors"
	"fmt"
	"io"
	"net"
	"net/netip"
	"os"
	"runtime"
	"strings"
	"time"
)

// Separate keys for the two certificate purposes. Local persistence is opt-in.
type attempt struct {
	slot           *os.File
	name           string
	client, server *ecdsa.PrivateKey
	requests       packet
	proof, nonce   [32]byte
}

func newAttempt(name string) (*attempt, error) {
	return newDeviceAttempt(name, netip.Addr{})
}

func newDeviceAttempt(name string, local netip.Addr) (*attempt, error) {
	if !validName(name) {
		return nil, errors.New("invalid participant name")
	}
	a := &attempt{name: name}
	hash := sha256.New()
	for n, target := range []**ecdsa.PrivateKey{&a.client, &a.server} {
		key, err := ecdsa.GenerateKey(elliptic.P521(), rand.Reader)
		if err != nil {
			return nil, err
		}
		*target = key
		csr, err := deviceCSR(name, local, key)
		if err != nil {
			return nil, err
		}
		a.requests = a.requests.data(uint64(n+1), pem.EncodeToMemory(&pem.Block{Type: "CERTIFICATE REQUEST", Bytes: csr}))
		pub, err := x509.MarshalPKIXPublicKey(&key.PublicKey)
		if err != nil {
			return nil, err
		}
		hash.Write(pub)
	}
	copy(a.proof[:], hash.Sum(nil))
	_, err := rand.Read(a.nonce[:])
	return a, err
}
func deviceCSR(name string, local netip.Addr, key *ecdsa.PrivateKey) ([]byte, error) {
	tpl := &x509.CertificateRequest{Subject: pkix.Name{CommonName: name}}
	if local.IsValid() {
		if !local.Is4() || (!local.IsPrivate() && !local.IsLoopback()) {
			return nil, badIdentity
		}
		tpl.IPAddresses = []net.IP{local.AsSlice()}
	}
	return x509.CreateCertificateRequest(rand.Reader, tpl, key)
}
func digest(domain string, parts ...[]byte) []byte {
	h := sha256.New()
	h.Write([]byte(domain))
	for _, part := range parts {
		h.Write(part)
	}
	return h.Sum(nil)
}
func commit(nonce, identity []byte) []byte {
	return digest("synergy dragon join code commitment", nonce, identity)
}
func matchCode(a, b, x, y []byte) string {
	if bytes.Compare(a, b) > 0 || (bytes.Equal(a, b) && bytes.Compare(x, y) > 0) {
		a, b = b, a
		x, y = y, x
	}
	sum := digest("synergy dragon join code", a, b, x, y)
	return fmt.Sprintf("%06d", binary.BigEndian.Uint64(sum)%1000000)
}

// Advertise only the comparison flow we implement. A missing capability must
// never turn an attended join into a fingerprint-only or one-sided approval.
const comparisonCapability = "join-code-digits"

func hello() packet { return packet(nil).number(1, 1).text(2, comparisonCapability).text(3, "0.4.1") }

func supportsComparison(h fields) bool {
	for _, capability := range h[2] {
		if capability.wire == 2 && string(capability.data) == comparisonCapability {
			return true
		}
	}
	return false
}
func step(n uint64) packet { return packet(nil).data(1, hello()).number(2, n) }

// Dragon identifies the joining computer on each request in the stream.
func (a *attempt) request(e *endpoint, n uint64) packet {
	return step(n).text(3, a.name).text(4, e.local.String()).text(5, runtime.GOOS)
}

type exchange interface {
	send(packet) error
	read() ([]byte, error)
}
type confirmation func(context.Context, string) bool

func (a *attempt) join(ctx context.Context, e *endpoint, c cluster, confirm confirmation) (*endpoint, error) {
	if strings.EqualFold(c.host, a.name) || !e.local.IsValid() {
		return nil, errors.New("invalid new identity")
	}
	first := a.request(e, 0).
		text(7, hex.EncodeToString(a.proof[:])).data(8, commit(a.nonce[:], a.proof[:]))
	s, err := e.open(ctx, bootstrap+"EnrollNetworkStream", first, true)
	if err != nil {
		return nil, err
	}
	defer s.close()
	return a.exchange(ctx, e, c, s, confirm)
}

func (a *attempt) exchange(ctx context.Context, e *endpoint, c cluster, s exchange, confirm confirmation) (*endpoint, error) {
	const (
		start    = 0
		pending  = 1
		accepted = 2
		denied   = 3
		complete = 4
		revealed = 5
	)
	var leaderCommit []byte
	fingerprint := e.fingerprint()
	phase := uint64(start)
	for i := 0; i < 160; i++ {
		if err := ctx.Err(); err != nil {
			return nil, err
		}
		raw, err := s.read()
		if err != nil {
			return nil, err
		}
		f, err := parse(raw)
		if err != nil {
			return nil, err
		}
		state := f.num(2)
		if state == denied {
			return nil, errors.New("enrollment declined by primary")
		}
		if state == start || len(f[1]) != 0 {
			h, err := parse(f.get(1), 2)
			if err != nil || h.num(1) != 1 {
				return nil, errors.New("incompatible enrollment protocol")
			}
			if state == start && !supportsComparison(h) {
				return nil, errors.New("primary did not advertise code comparison")
			}
		}
		if len(f[3]) != 0 && !strings.EqualFold(f.str(3), c.host) {
			return nil, errors.New("primary changed during enrollment")
		}
		if state != phase && !(phase == pending && state == accepted) {
			return nil, errors.New("unexpected enrollment state")
		}
		switch state {
		case start:
			id, err := hex.DecodeString(f.str(5))
			if err != nil || subtle.ConstantTimeCompare(id, fingerprint[:]) != 1 {
				return nil, errors.New("primary fingerprint did not match the discovery connection")
			}
			if len(f.get(7)) != 32 {
				return nil, errors.New("missing primary commitment")
			}
			leaderCommit = f.get(7)
			if err := s.send(a.request(e, 4).data(9, a.nonce[:])); err != nil {
				return nil, err
			}
			phase = revealed
		case revealed:
			nonce := f.get(8)
			if len(nonce) != 32 || subtle.ConstantTimeCompare(leaderCommit, commit(nonce, fingerprint[:])) != 1 {
				return nil, errors.New("invalid primary commitment")
			}
			// Enter the waiting state on both ends before displaying the code.
			// No certificate request can be sent until both sides agree.
			if err := s.send(a.request(e, 1)); err != nil {
				return nil, err
			}
			if !confirm(ctx, matchCode(a.proof[:], fingerprint[:], a.nonce[:], nonce)) || ctx.Err() != nil {
				_ = s.send(a.request(e, 5))
				return nil, errors.New("local comparison declined or expired")
			}
			phase = pending
		case pending:
			select {
			case <-ctx.Done():
				return nil, ctx.Err()
			case <-time.After(time.Second):
			}
			if err := s.send(a.request(e, 1)); err != nil {
				return nil, err
			}
		case accepted:
			if err := s.send(a.request(e, 2).data(6, a.requests)); err != nil {
				return nil, err
			}
			phase = complete
		case complete:
			// The primary may already have registered the device. Preserve this
			// exact issuance on the TV for recovery. It confers no trust: both
			// this path and resume must pass the same full authorization checks.
			if a.slot != nil && len(f.get(6)) > 0 {
				if err := a.saveIdentity(e, c, f.get(6)); err != nil {
					return nil, err
				}
			}
			remote, err := a.authorize(f.get(6), e)
			if err != nil {
				return nil, err
			}
			// A primary can finish the RPC with COMPLETE and close its read
			// side first. Require clean terminal gRPC status in either case.
			if err = s.send(a.request(e, 3)); err != nil && !errors.Is(err, io.ErrClosedPipe) {
				return nil, err
			}
			if stream, ok := s.(*rpcStream); ok {
				stream.writer.Close()
			}
			if _, err = s.read(); err != io.EOF {
				if err == nil {
					return nil, malformed
				}
				return nil, err
			}
			return remote, nil
		}
	}
	return nil, errors.New("enrollment message limit")
}

// Certificate fields can contain a PEM chain. Only the first certificate
// in a leaf field may be a leaf. Repeated authorities must match exactly.
func issuedPair(f fields) ([4]*x509.Certificate, error) {
	var certs [4]*x509.Certificate
	for i := 0; i < 4; i++ {
		data := bytes.TrimSpace(f.get(uint64(i + 1)))
		if len(data) > 48<<10 {
			return certs, malformed
		}
		for j := 0; len(data) > 0; j++ {
			if j >= 3 || !bytes.HasPrefix(data, []byte("-----BEGIN CERTIFICATE-----")) {
				return certs, fmt.Errorf("invalid certificate envelope in field %d", i+1)
			}
			b, tail := pem.Decode(data)
			if b == nil || b.Type != "CERTIFICATE" || len(b.Headers) != 0 ||
				bytes.Count(data[:len(data)-len(tail)], []byte("-----BEGIN ")) != 1 {
				return certs, malformed
			}
			cert, err := x509.ParseCertificate(b.Bytes)
			if err != nil {
				return certs, fmt.Errorf("invalid certificate in field %d", i+1)
			}
			data = bytes.TrimSpace(tail)
			if i < 2 && j == 0 {
				if cert.IsCA {
					return certs, errors.New("invalid issued leaf")
				}
				certs[i] = cert
				continue
			}
			if !cert.IsCA {
				return certs, errors.New("unexpected extra leaf")
			}
			k := 2
			if cert.CheckSignatureFrom(cert) == nil {
				k = 3
			}
			if i >= 2 && j == 0 && i != k {
				return certs, errors.New("invalid certificate authority role")
			}
			if certs[k] != nil && !cert.Equal(certs[k]) {
				return certs, errors.New("conflicting certificate authorities")
			}
			certs[k] = cert
		}
	}
	for i, cert := range certs {
		if cert == nil {
			return certs, fmt.Errorf("missing certificate role %d", i+1)
		}
	}
	return certs, nil
}

// Validate the whole issuance, including both of our key pairs and the
// previously compared primary, before using the new identity for any RPC.
func (a *attempt) authorize(bundle []byte, e *endpoint) (*endpoint, error) {
	f, err := parse(bundle)
	if err != nil {
		return nil, err
	}
	certs, err := issuedPair(f)
	if err != nil {
		return nil, err
	}
	client, server, issuer, root := certs[0], certs[1], certs[2], certs[3]
	if !root.IsCA || !issuer.IsCA || root.CheckSignatureFrom(root) != nil || issuer.CheckSignatureFrom(root) != nil || client.IsCA || server.IsCA ||
		!a.client.PublicKey.Equal(client.PublicKey) || !a.server.PublicKey.Equal(server.PublicKey) {
		return nil, errors.New("certificate authority or issued public key mismatch")
	}
	roots, chain := x509.NewCertPool(), x509.NewCertPool()
	roots.AddCert(root)
	chain.AddCert(issuer)
	host, _, err := net.SplitHostPort(e.addr)
	if err != nil {
		return nil, err
	}
	for i, cert := range []*x509.Certificate{client, server, e.leaf} {
		usage := x509.ExtKeyUsageServerAuth
		if i == 0 {
			usage = x509.ExtKeyUsageClientAuth
		}
		opts := x509.VerifyOptions{Roots: roots, Intermediates: chain, KeyUsages: []x509.ExtKeyUsage{usage}}
		if i == 2 {
			opts.DNSName = host
		}
		if _, err = cert.Verify(opts); err != nil {
			return nil, errors.New("issued chain does not bind all participants")
		}
	}
	own := tls.Certificate{Certificate: [][]byte{client.Raw, issuer.Raw}, PrivateKey: a.client, Leaf: client}
	cfg := &tls.Config{RootCAs: roots, ServerName: host, NextProtos: []string{"h2"}, MinVersion: tls.VersionTLS12,
		VerifyConnection: func(cs tls.ConnectionState) error {
			if len(cs.PeerCertificates) == 0 || !bytes.Equal(cs.PeerCertificates[0].Raw, e.leaf.Raw) {
				return errors.New("primary changed")
			}
			return nil
		}}
	// A server accepting anonymous HTTP/2 must not count as a member check.
	// Track the request on this handshake only, including after reconnects.
	transport := makeTransport(cfg)
	transport.DialTLSContext = func(ctx context.Context, network, addr string) (net.Conn, error) {
		config := cfg.Clone()
		presented := false
		config.GetClientCertificate = func(request *tls.CertificateRequestInfo) (*tls.Certificate, error) {
			if err := request.SupportsCertificate(&own); err != nil {
				return nil, errors.New("primary did not accept the issued certificate type")
			}
			presented = true
			return &own, nil
		}
		dialer := tls.Dialer{NetDialer: &net.Dialer{Timeout: 5 * time.Second}, Config: config}
		conn, err := dialer.DialContext(ctx, network, addr)
		if err != nil {
			return nil, err
		}
		if !presented || conn.(*tls.Conn).ConnectionState().NegotiatedProtocol != "h2" {
			conn.Close()
			return nil, errors.New("primary did not negotiate authenticated HTTP/2")
		}
		return conn, nil
	}
	ownServer := tls.Certificate{Certificate: [][]byte{server.Raw, issuer.Raw}, PrivateKey: a.server, Leaf: server}
	return &endpoint{addr: e.addr, leaf: e.leaf, local: e.local, transport: transport, member: &memberTLS{client: own, server: ownServer, roots: roots}}, nil
}
