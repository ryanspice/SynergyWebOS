package main

import (
	"bytes"
	"context"
	"crypto/ecdsa"
	"crypto/elliptic"
	"crypto/x509"
	"encoding/pem"
	"errors"
	"io"
	"os"
	"runtime"
	"strings"
	"time"
)

// The operator opens a private file on the device before dropping privileges.
// No filename, credential or encoded private material passes through the CLI.
// A new enrollment can only fill an empty slot. A reconnect is read-only.
const maxIdentity = 128 << 10

var badIdentity = errors.New("invalid or changed local peer identity")
var badSlot = errors.New("expected a private device identity file on descriptor 3")

func identityFile(create bool) (*os.File, error) {
	if runtime.GOOS != "linux" {
		return nil, badSlot
	}
	f := os.NewFile(3, "device identity")
	if f == nil {
		return nil, badSlot
	}
	if err := validateSlot(f, create); err != nil {
		f.Close()
		return nil, err
	}
	return f, nil
}

func validateSlot(f *os.File, create bool) error {
	st, err := f.Stat()
	if err != nil || !st.Mode().IsRegular() || st.Mode().Perm() != 0600 || (st.Size() == 0) != create || st.Size() > maxIdentity {
		return badSlot
	}
	if pos, err := f.Seek(0, io.SeekCurrent); err != nil || pos != 0 {
		return badSlot
	}
	return nil
}

func (a *attempt) saveIdentity(e *endpoint, c cluster, bundle []byte) error {
	if err := validateSlot(a.slot, true); err != nil {
		return err
	}
	client, err := x509.MarshalECPrivateKey(a.client)
	if err != nil {
		return badIdentity
	}
	defer clear(client)
	server, err := x509.MarshalECPrivateKey(a.server)
	if err != nil {
		return badIdentity
	}
	defer clear(server)
	pin := e.fingerprint()
	payload := make(packet, 0, len(client)+len(server)+len(bundle)+1024)
	payload = payload.number(1, 1).text(2, a.name).text(3, c.host).text(4, c.id).data(5, pin[:]).data(6, client).data(7, server).data(8, bundle)
	defer clear(payload)
	if len(payload) > maxIdentity {
		return badIdentity
	}
	if n, err := a.slot.Write(payload); err != nil || n != len(payload) || a.slot.Sync() != nil {
		return errors.New("could not persist TV identity for verification")
	}
	return nil
}

func restoreIdentity(f *os.File, e *endpoint, c cluster, name string) (*endpoint, error) {
	if err := validateSlot(f, false); err != nil {
		return nil, err
	}
	b, err := io.ReadAll(io.LimitReader(f, maxIdentity+1))
	defer clear(b)
	if err != nil || len(b) > maxIdentity {
		return nil, badIdentity
	}
	v, err := parse(b)
	pin := e.fingerprint()
	if err != nil || len(v) != 8 || v.num(1) != 1 || v.str(2) != name || !strings.EqualFold(v.str(3), c.host) || v.str(4) != c.id || !bytes.Equal(v.get(5), pin[:]) {
		return nil, badIdentity
	}
	a := &attempt{name: name}
	a.client, err = x509.ParseECPrivateKey(v.get(6))
	if err != nil || a.client.Curve != elliptic.P521() {
		return nil, badIdentity
	}
	a.server, err = x509.ParseECPrivateKey(v.get(7))
	if err != nil || a.server.Curve != elliptic.P521() {
		return nil, badIdentity
	}
	return a.authorize(v.get(8), e)
}

// Reuse only this member's keys and identity. Write a new, separate slot
// after verifying the requested address and a fresh authenticated Ping.
func renewAddress(peer *endpoint, c cluster, name string, dest *os.File) error {
	if err := validateSlot(dest, true); err != nil {
		return err
	}
	if peer.member == nil || !validName(name) || !peer.local.IsValid() || strings.EqualFold(name, c.host) {
		return badIdentity
	}
	m := peer.member
	if !strings.EqualFold(m.client.Leaf.Subject.CommonName, name) || !strings.EqualFold(m.server.Leaf.Subject.CommonName, name) {
		return badIdentity
	}
	if m.server.Leaf.VerifyHostname(peer.local.String()) == nil {
		return errors.New("TV address already certified")
	}
	a := &attempt{name: name, client: m.client.PrivateKey.(*ecdsa.PrivateKey), server: m.server.PrivateKey.(*ecdsa.PrivateKey), slot: dest}
	req := packet(nil).text(1, name)
	for i, k := range []*ecdsa.PrivateKey{a.client, a.server} {
		der, err := deviceCSR(name, peer.local, k)
		if err != nil {
			return err
		}
		req = req.data(uint64(i+2), pem.EncodeToMemory(&pem.Block{Type: "CERTIFICATE REQUEST", Bytes: der}))
	}
	ctx, cancel := context.WithTimeout(context.Background(), 12*time.Second)
	defer cancel()
	defer peer.transport.CloseIdleConnections()
	bundle, err := peer.unary(ctx, peerAPI+"RenewCertificates", req)
	if err != nil {
		return err
	}
	renewed, err := a.authorize(bundle, peer)
	if err != nil {
		return err
	}
	defer renewed.transport.CloseIdleConnections()
	n := renewed.member
	if !n.roots.Equal(m.roots) || !strings.EqualFold(n.client.Leaf.Subject.CommonName, name) || !strings.EqualFold(n.server.Leaf.Subject.CommonName, name) || n.server.Leaf.VerifyHostname(peer.local.String()) != nil {
		return errors.New("invalid renewed TV certificate binding")
	}
	if _, err := checkMember(ctx, renewed, name); err != nil {
		return err
	}
	return a.saveIdentity(peer, c, bundle)
}
