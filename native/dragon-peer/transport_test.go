package main

import (
	"bytes"
	"context"
	"crypto/tls"
	"crypto/x509"
	"encoding/hex"
	"encoding/pem"
	"io"
	"net/http"
	"net/http/httptest"
	"net/netip"
	"os"
	"runtime"
	"sync/atomic"
	"testing"
	"time"
)

// Exercise the real HTTP/2 transport, with a fresh CA, ephemeral peer keys and
// a loopback-only primary. An anonymous endpoint returns the same Ping body
// if reached, so a successful negative test depends on the TLS check.
func TestEnrollmentOverHTTP2(t *testing.T) {
	for _, tc := range []struct {
		name string
		auth tls.ClientAuthType
	}{
		{"mutual", tls.VerifyClientCertIfGiven},
		{"anonymous", tls.NoClientCert},
	} {
		t.Run(tc.name, func(t *testing.T) {
			a, err := newAttempt("fixture-tv")
			if err != nil {
				t.Fatal(err)
			}
			rootKey, issuerKey, primaryKey := key(t), key(t), key(t)
			root := issue(t, rootKey, nil, rootKey, 0)
			issuer := issue(t, issuerKey, root, rootKey, 0)
			primary := issue(t, primaryKey, issuer, issuerKey, x509.ExtKeyUsageServerAuth)
			client := issue(t, a.client, issuer, issuerKey, x509.ExtKeyUsageClientAuth)
			server := issue(t, a.server, issuer, issuerKey, x509.ExtKeyUsageServerAuth)
			var bundle packet
			for i, c := range []*x509.Certificate{client, server, issuer, root} {
				bundle = bundle.data(uint64(i+1), pem.EncodeToMemory(&pem.Block{Type: "CERTIFICATE", Bytes: c.Raw}))
			}
			parts, err := parse(bundle)
			if err != nil {
				t.Fatal(err)
			}
			chain := append(bytes.Clone(parts.get(3)), parts.get(4)...)
			clientChain := append(bytes.Clone(parts.get(1)), chain...)
			serverChain := append(bytes.Clone(parts.get(2)), chain...)
			bundle = packet(nil).data(1, clientChain).data(2, serverChain)
			for _, bad := range []packet{
				packet(nil).data(1, append(bytes.Clone(clientChain), byte('x'))).data(2, serverChain),
				packet(nil).data(1, append(bytes.Clone(parts.get(1)), parts.get(2)...)).data(2, serverChain),
				packet(nil).data(1, parts.get(1)).data(2, parts.get(2)),
				packet(nil).data(1, clientChain).data(2, serverChain).data(3, parts.get(4)),
			} {
				if _, err := a.authorize(bad, &endpoint{addr: "127.0.0.1:1234", leaf: primary}); err == nil {
					t.Fatal("invalid chain accepted")
				}
			}
			id := digest("", primary.Raw)
			nonce := bytes.Repeat([]byte{123}, 32)
			var compared, pinged atomic.Bool
			srv := httptest.NewUnstartedServer(http.HandlerFunc(func(w http.ResponseWriter, r *http.Request) {
				if r.ProtoMajor != 2 || r.Method != "POST" {
					t.Error("wrong transport")
					return
				}
				w.Header().Set("Content-Type", "application/grpc")
				w.Header().Set("Trailer", "Grpc-Status")
				w.WriteHeader(200)
				w.(http.Flusher).Flush()
				send := func(p packet) {
					if _, err := w.Write(frame(p)); err != nil {
						t.Error("write frame")
					}
					w.(http.Flusher).Flush()
				}
				read := func() fields {
					var h [5]byte
					if _, err := io.ReadFull(r.Body, h[:]); err != nil {
						t.Error("missing request")
						return nil
					}
					b, err := readRecord(h, r.Body)
					if err != nil {
						t.Error("bad frame")
						return nil
					}
					f, err := parse(b)
					if err != nil {
						t.Error("bad request")
						return nil
					}
					if r.URL.Path == bootstrap+"EnrollNetworkStream" && (f.str(3) != a.name || f.str(4) != "127.0.0.1" || f.str(5) != runtime.GOOS) {
						t.Error("inconsistent identity across enrollment steps")
					}
					return f
				}
				switch r.URL.Path {
				case bootstrap + "GetClusterInfo":
					if len(read()) != 0 || len(r.TLS.PeerCertificates) != 0 {
						t.Error("identity supplied to discovery")
					}
					send(packet(nil).number(1, 1).text(2, "fixture-primary").text(3, "fixture-profile").text(4, "primary"))
				case bootstrap + "EnrollNetworkStream":
					first := read()
					h, err := parse(first.get(1), 2)
					if err != nil || !supportsComparison(h) || first.num(2) != 0 || first.str(3) != a.name || first.str(7) != hex.EncodeToString(a.proof[:]) || len(first[6]) != 0 || len(r.TLS.PeerCertificates) != 0 {
						t.Error("invalid initial join")
						return
					}
					send(packet(nil).data(1, hello()).text(3, "fixture-primary").text(5, hex.EncodeToString(id)).data(7, commit(nonce, id)))
					reveal := read()
					if reveal.num(2) != 4 || len(reveal[6]) != 0 || !bytes.Equal(first.get(8), commit(reveal.get(9), a.proof[:])) {
						t.Error("bad reveal")
						return
					}
					send(packet(nil).number(2, 5).data(8, nonce))
					wait := read()
					if wait.num(2) != 1 || len(wait[6]) != 0 {
						t.Error("early certificate request")
						return
					}
					send(packet(nil).number(2, 2))
					certs := read()
					if !compared.Load() || certs.num(2) != 2 || !bytes.Equal(certs.get(6), a.requests) {
						t.Error("unapproved CSR")
						return
					}
					send(packet(nil).number(2, 4).data(6, bundle))
					if read().num(2) != 3 {
						t.Error("receipt missing")
						return
					}
				case peerAPI + "Ping":
					pinged.Store(true)
					if len(r.TLS.VerifiedChains) == 0 || !r.TLS.PeerCertificates[0].Equal(client) || read().str(2) != a.name {
						t.Error("unauthenticated ping")
					}
					profile := packet(nil).data(1, packet(nil).text(1, "fixture-profile")).text(2, "fixture-profile")
					send(packet(nil).data(1, hello()).data(6, profile).data(7, packet(nil).text(1, a.name).data(2, profile)))
				case peerAPI + "WatchChangeFeed":
					req := read()
					if len(r.TLS.VerifiedChains) == 0 || req.str(1) != a.name || req.str(2) != "fixture-profile" || len(req[3]) > 0 || !bytes.Equal(req.get(4), hello()) {
						t.Error("unbound feed request")
					}
					send(packet(nil).data(1, packet(nil).text(1, "fixture-profile")))
					snapshot := packet(nil).data(4, packet(nil).text(1, a.name)).data(4, packet(nil).text(1, "other")).data(5, packet(nil).text(1, "other"))
					send(packet(nil).data(2, snapshot))
				case peerAPI + "RenewCertificates":
					req := read()
					if len(r.TLS.VerifiedChains) == 0 || req.str(1) != a.name {
						t.Error("renewal binding")
					}
					for i, leaf := range []*x509.Certificate{client, server} {
						b, _ := pem.Decode(req.get(uint64(i + 2)))
						if b == nil {
							t.Error("missing renewal request")
							return
						}
						csr, err := x509.ParseCertificateRequest(b.Bytes)
						if err != nil || csr.CheckSignature() != nil || csr.Subject.CommonName != a.name || !bytes.Equal(csr.RawSubjectPublicKeyInfo, leaf.RawSubjectPublicKeyInfo) || len(csr.IPAddresses) != 1 || csr.IPAddresses[0].String() != "127.0.0.1" {
							t.Error("invalid renewed key, name or address")
						}
					}
					send(bundle)
				default:
					t.Error("unexpected method")
				}
				w.Header().Set("Grpc-Status", "0")
			}))
			pool := x509.NewCertPool()
			pool.AddCert(root)
			srv.EnableHTTP2 = true
			srv.TLS = &tls.Config{Certificates: []tls.Certificate{{Certificate: [][]byte{primary.Raw, issuer.Raw}, PrivateKey: primaryKey}}, ClientAuth: tc.auth, ClientCAs: pool}
			srv.StartTLS()
			defer srv.Close()
			ctx, cancel := context.WithTimeout(context.Background(), 8*time.Second)
			defer cancel()
			e, err := discover(ctx, srv.Listener.Addr().String())
			if err != nil {
				t.Fatal(err)
			}
			defer e.transport.CloseIdleConnections()
			c, err := e.primary(ctx)
			if err != nil {
				t.Fatal(err)
			}
			if runtime.GOOS == "linux" && tc.auth != tls.NoClientCert {
				a.slot, err = os.CreateTemp(t.TempDir(), "fixture")
				if err != nil {
					t.Fatal(err)
				}
				defer a.slot.Close()
			}
			peer, err := a.join(ctx, e, c, func(_ context.Context, code string) bool {
				compared.Store(code == matchCode(id, a.proof[:], nonce, a.nonce[:]))
				return compared.Load()
			})
			if err != nil {
				t.Fatal(err)
			}
			defer peer.transport.CloseIdleConnections()
			membership, err := checkMember(ctx, peer, a.name)
			if tc.auth == tls.NoClientCert {
				if err == nil || pinged.Load() {
					t.Fatal("anonymous access counted as a member ping")
				}
			} else if err != nil || !pinged.Load() || !membership.sameActive {
				t.Fatal("verified profile report missing", err)
			} else if flags, err := readRegistration(ctx, peer, c.id, a.name); err != nil || flags != (registration{host: true}) {
				t.Fatal("wrong registration report", err)
			}
			if a.slot != nil {
				t.Run("renew", func(t *testing.T) {
					slot, err := os.CreateTemp(t.TempDir(), "new")
					if err != nil {
						t.Fatal(err)
					}
					defer slot.Close()
					old := *peer
					m := *peer.member
					old.member = &m
					stale := *m.server.Leaf
					stale.IPAddresses = nil
					m.server.Leaf = &stale
					old.local = netip.MustParseAddr("127.0.0.1")
					if err := renewAddress(&old, c, a.name, slot); err != nil {
						t.Fatal(err)
					}
					if err := renewAddress(&old, c, a.name, slot); err == nil {
						t.Fatal("renewal overwrote slot")
					}
				})
				t.Run("unverified slot is never trusted", func(t *testing.T) {
					broken := *a
					slot, err := os.CreateTemp(t.TempDir(), "invalid")
					if err != nil {
						t.Fatal(err)
					}
					defer slot.Close()
					broken.slot = slot
					s := &fixtureStream{in: []packet{
						packet(nil).data(1, hello()).text(5, hex.EncodeToString(id)).data(7, commit(nonce, id)),
						packet(nil).number(2, 5).data(8, nonce),
						packet(nil).number(2, 2),
						packet(nil).number(2, 4).data(6, packet(nil).text(1, "broken")),
					}}
					if peer, err := broken.exchange(ctx, e, c, s, func(context.Context, string) bool { return true }); err == nil || peer != nil || len(s.out) != 3 {
						t.Fatal("unverified bundle acknowledged or used")
					}
					f, err := os.Open(slot.Name())
					if err != nil {
						t.Fatal(err)
					}
					defer f.Close()
					if validateSlot(f, false) != nil {
						t.Fatal("missing recovery record")
					}
					if peer, err := restoreIdentity(f, e, c, a.name); err == nil || peer != nil {
						t.Fatal("unverified bundle restored")
					}
				})
				if a.saveIdentity(e, c, bundle) == nil {
					t.Fatal("overwrote existing identity")
				}
				for _, sample := range []struct {
					cluster cluster
					name    string
					pass    bool
				}{
					{cluster{c.host, "other"}, a.name, false}, {cluster{"other", c.id}, a.name, false}, {c, "other", false}, {c, a.name, true},
				} {
					f, err := os.Open(a.slot.Name())
					if err != nil {
						t.Fatal(err)
					}
					restored, err := restoreIdentity(f, e, sample.cluster, sample.name)
					f.Close()
					if (err == nil) != sample.pass {
						t.Fatal("identity binding", err)
					}
					if !sample.pass {
						continue
					}
					defer restored.transport.CloseIdleConnections()
					pinged.Store(false)
					m, err := checkMember(ctx, restored, a.name)
					if err != nil || !m.sameActive || !pinged.Load() {
						t.Fatal("resume failed", err)
					}
				}
			}
		})
	}
}
