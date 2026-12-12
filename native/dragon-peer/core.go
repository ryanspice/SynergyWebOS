package main

import (
	"bytes"
	"context"
	"crypto/ecdsa"
	"crypto/elliptic"
	"crypto/rand"
	"crypto/sha256"
	"crypto/tls"
	"crypto/x509"
	"crypto/x509/pkix"
	"encoding/binary"
	"encoding/hex"
	"errors"
	"fmt"
	"io"
	"math/big"
	"net"
	"os"
	"strings"
	"time"
)

type inputCheck struct {
	slot             *os.File
	create, register bool
	session          bool
}

func coreKey(slot *os.File, create bool, name string, c cluster) (tls.Certificate, error) {
	var empty tls.Certificate
	if !validName(name) || strings.EqualFold(name, c.host) || c.id == "" {
		return empty, badIdentity
	}
	if err := validateSlot(slot, create); err != nil {
		return empty, err
	}
	var data []byte
	if create {
		key, err := ecdsa.GenerateKey(elliptic.P256(), rand.Reader)
		if err != nil {
			return empty, badIdentity
		}
		serial, err := rand.Int(rand.Reader, new(big.Int).Lsh(big.NewInt(1), 128))
		if err != nil {
			return empty, badIdentity
		}
		now := time.Now()
		tpl := &x509.Certificate{SerialNumber: serial, Subject: pkix.Name{CommonName: name}, NotBefore: now.Add(-time.Minute), NotAfter: now.AddDate(1, 0, 0), KeyUsage: x509.KeyUsageDigitalSignature, ExtKeyUsage: []x509.ExtKeyUsage{x509.ExtKeyUsageClientAuth}, BasicConstraintsValid: true}
		leaf, err := x509.CreateCertificate(rand.Reader, tpl, tpl, &key.PublicKey, key)
		if err != nil {
			return empty, badIdentity
		}
		der, err := x509.MarshalECPrivateKey(key)
		if err != nil {
			return empty, badIdentity
		}
		defer clear(der)
		data = packet(nil).text(1, name).text(2, c.host).text(3, c.id).data(4, leaf).data(5, der)
		defer clear(data)
		if n, err := slot.Write(data); err != nil || n != len(data) || slot.Sync() != nil {
			return empty, badSlot
		}
	} else {
		var err error
		data, err = io.ReadAll(io.LimitReader(slot, maxIdentity+1))
		defer clear(data)
		if err != nil || len(data) > maxIdentity {
			return empty, badSlot
		}
	}
	fields, err := parse(data)
	if err != nil || len(fields) != 5 || fields.str(1) != name || !strings.EqualFold(fields.str(2), c.host) || fields.str(3) != c.id {
		return empty, badIdentity
	}
	leaf, err := x509.ParseCertificate(bytes.Clone(fields.get(4)))
	if err != nil || leaf.IsCA || leaf.Subject.CommonName != name || time.Now().Before(leaf.NotBefore) || time.Now().After(leaf.NotAfter) || leaf.CheckSignature(leaf.SignatureAlgorithm, leaf.RawTBSCertificate, leaf.Signature) != nil {
		return empty, badIdentity
	}
	key, err := x509.ParseECPrivateKey(fields.get(5))
	if err != nil || key.Curve != elliptic.P256() || !key.PublicKey.Equal(leaf.PublicKey) {
		return empty, badIdentity
	}
	return tls.Certificate{Certificate: [][]byte{leaf.Raw}, Leaf: leaf, PrivateKey: key}, nil
}

func coreFingerprint(cert *x509.Certificate) string {
	hash := sha256.Sum256(cert.Raw)
	return hex.EncodeToString(hash[:])
}

func validPin(pin string) bool {
	b, err := hex.DecodeString(pin)
	return err == nil && len(b) == sha256.Size && hex.EncodeToString(b) == pin
}

func registrationRequest(name, feed, pin string, record registration) (packet, error) {
	if !validName(name) || feed == "" || !record.host || !record.screen || !record.placed || record.fingerprint || record.pin != "" || !validPin(pin) {
		return nil, errors.New("TV input registration refused locally")
	}
	// SubmitChange is restricted to the TV's own public Core fingerprint.
	op := packet(nil).data(5, packet(nil).text(1, name).text(2, pin))
	return packet(nil).text(1, name).text(2, feed).data(3, op), nil
}

func (a *inputCheck) check(ctx context.Context, e *endpoint, c cluster, name, feed string) error {
	if e.member == nil || !strings.EqualFold(e.member.client.Leaf.Subject.CommonName, name) || strings.EqualFold(c.host, name) {
		return badIdentity
	}
	r, err := readRegistration(ctx, e, feed, name, c.host)
	if err != nil {
		return err
	}
	if !r.host || !r.screen || !r.placed || !validPin(r.primaryPin) || r.approvalState == "denied" || r.approvalState == "blocked" || r.approvalState == "rejected" {
		return errors.New("missing or blocked TV input registration")
	}
	if a.create && r.fingerprint {
		return errors.New("TV input certificate already registered")
	}
	if a.session && !r.displayMatches {
		return errors.New("TV input surface not registered at expected size")
	}
	own, err := coreKey(a.slot, a.create, name, c)
	if err != nil {
		return err
	}
	pin := coreFingerprint(own.Leaf)
	if a.register && !r.fingerprint {
		req, err := registrationRequest(name, feed, pin, r)
		if err != nil {
			return err
		}
		response, err := e.unary(ctx, peerAPI+"SubmitChange", req)
		if err != nil {
			return err
		}
		result, err := parse(response)
		if err != nil || len(result.get(1)) == 0 {
			return errors.New("missing TV input registration receipt")
		}
		latest, err := readRegistration(ctx, e, feed, name, c.host)
		if err != nil {
			return err
		}
		if latest.primaryPin != r.primaryPin || !latest.host || !latest.screen {
			return badIdentity
		}
		r = latest
	}
	if r.pin != pin {
		return errors.New("TV input fingerprint absent or different")
	}
	fmt.Println("TV input fingerprint verified in authenticated profile")
	host, _, err := net.SplitHostPort(e.addr)
	if err != nil {
		return badIdentity
	}
	conn, err := coreDial(ctx, net.JoinHostPort(host, "24800"), own, r.primaryPin)
	if err != nil {
		return err
	}
	defer conn.Close()
	fmt.Println("TV input TLS verified against the paired primary")
	if err := conn.SetDeadline(time.Now().Add(5 * time.Second)); err != nil {
		return err
	}
	var header [4]byte
	if _, err := io.ReadFull(conn, header[:]); err != nil {
		return errors.New("TV input TLS ended before Core greeting")
	}
	size := binary.BigEndian.Uint32(header[:])
	if size < 8 || size > 128 {
		return errors.New("unexpected Core greeting size")
	}
	payload := make([]byte, size)
	if _, err := io.ReadFull(conn, payload); err != nil {
		return errors.New("TV input incomplete Core greeting")
	}
	for _, label := range []string{"Synergy", "Deskflow", "Dragon"} {
		if len(payload) == len(label)+4 && bytes.HasPrefix(payload, []byte(label)) {
			fmt.Printf("TV input greeting: %s %d.%d\n", label, binary.BigEndian.Uint16(payload[len(label):]), binary.BigEndian.Uint16(payload[len(label)+2:]))
			if a.session {
				if !bytes.Equal(payload, []byte("Synergy\x00\x01\x00\x08")) {
					return errors.New("unexpected Dragon Core version")
				}
				return runInput(ctx, conn, payload, r)
			}
			return nil
		}
	}
	return errors.New("unexpected Core protocol greeting")
}

// The authenticated Core stream goes only to our inherited local socketpair.
// It cannot be redirected to a port or a filesystem socket by the remote peer.
func runInput(ctx context.Context, conn net.Conn, greeting []byte, r registration) error {
	f := os.NewFile(5, "local TV input")
	if f == nil {
		return badSlot
	}
	local, err := net.FileConn(f)
	f.Close()
	if err != nil {
		return badSlot
	}
	defer local.Close()
	if _, ok := local.(*net.UnixConn); !ok {
		return badSlot
	}
	header := inputHeader(r, greeting)
	if header == nil {
		return malformed
	}
	if err := conn.SetDeadline(time.Time{}); err != nil {
		return err
	}
	if n, err := local.Write(header); err != nil || n != len(header) {
		return badSlot
	}
	done := make(chan struct{}, 2)
	pump := func(dst, src net.Conn) {
		_, _ = io.CopyBuffer(dst, src, make([]byte, 16<<10))
		done <- struct{}{}
	}
	go pump(local, conn)
	go pump(conn, local)
	select {
	case <-ctx.Done():
		return nil
	case <-done:
		return errors.New("TV input stream ended")
	}
}

func inputHeader(r registration, greeting []byte) []byte {
	if !r.displayMatches || r.surfaceWidth != tvWidth || r.surfaceHeight != tvHeight {
		return nil
	}
	// Core frames use a four-byte length with no gRPC compression byte.
	b := binary.BigEndian.AppendUint16(nil, uint16(r.surfaceWidth))
	b = binary.BigEndian.AppendUint16(b, uint16(r.surfaceHeight))
	b = binary.BigEndian.AppendUint32(b, uint32(len(greeting)))
	return append(b, greeting...)
}

func coreDial(ctx context.Context, addr string, own tls.Certificate, pin string) (net.Conn, error) {
	if !validPin(pin) {
		return nil, badIdentity
	}
	verified, presented := false, false
	cfg := &tls.Config{MinVersion: tls.VersionTLS12,
		// The authenticated, active profile supplies this exact Core leaf pin.
		// Complete the pin check before making any client certificate available.
		InsecureSkipVerify: true,
		VerifyConnection: func(s tls.ConnectionState) error {
			if len(s.PeerCertificates) == 0 {
				return badIdentity
			}
			peer := s.PeerCertificates[0]
			if coreFingerprint(peer) != pin || time.Now().Before(peer.NotBefore) || time.Now().After(peer.NotAfter) {
				return badIdentity
			}
			verified = true
			return nil
		},
		GetClientCertificate: func(req *tls.CertificateRequestInfo) (*tls.Certificate, error) {
			if !verified || req.SupportsCertificate(&own) != nil {
				return nil, badIdentity
			}
			presented = true
			return &own, nil
		}}
	d := tls.Dialer{NetDialer: &net.Dialer{Timeout: 5 * time.Second}, Config: cfg}
	conn, err := d.DialContext(ctx, "tcp4", addr)
	if err != nil {
		if !verified {
			return nil, errors.New("TV input TLS did not verify primary pin")
		}
		return nil, errors.New("TV input TLS client handshake failed")
	}
	if !verified || !presented {
		conn.Close()
		return nil, errors.New("TV input TLS did not request this member identity")
	}
	return conn, nil
}
