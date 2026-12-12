package main

import (
	"bytes"
	"context"
	"crypto/sha256"
	"crypto/tls"
	"crypto/x509"
	"encoding/binary"
	"errors"
	"fmt"
	"io"
	"net"
	"net/http"
	"net/netip"
	"strconv"
	"strings"
	"time"
)

// This participant implements only the messages it consumes. No generated
// vendor bindings, service configuration, or desktop credentials are needed.
const (
	bootstrap = "/api.bootstrap.v1.BootstrapAPI/"
	peerAPI   = "/api.peer.v1.PeerAPI/"
	maxRecord = 512 << 10
)

var malformed = errors.New("invalid or oversized Dragon message")

type packet []byte

func (p packet) number(id, v uint64) packet {
	p = binary.AppendUvarint(p, id<<3)
	return binary.AppendUvarint(p, v)
}
func (p packet) data(id uint64, v []byte) packet {
	p = binary.AppendUvarint(p, id<<3|2)
	p = binary.AppendUvarint(p, uint64(len(v)))
	return append(p, v...)
}
func (p packet) text(id uint64, v string) packet { return p.data(id, []byte(v)) }

type field struct {
	wire  byte
	data  []byte
	value uint64
}
type fields map[uint64][]field

// Length-delimited records may be repeated. Reject duplicate scalar identities
// and mismatched wire types instead of accepting an ambiguous last value.
func parse(b []byte, repeated ...uint64) (fields, error) {
	if len(b) > maxRecord {
		return nil, malformed
	}
	out := fields{}
	for count := 0; len(b) > 0; count++ {
		if count >= 4096 {
			return nil, malformed
		}
		tag, n := binary.Uvarint(b)
		if n <= 0 || tag < 8 || tag>>3 > 0x1fffffff {
			return nil, malformed
		}
		b = b[n:]
		id := tag >> 3
		f := field{wire: byte(tag & 7)}
		switch f.wire {
		case 0:
			f.value, n = binary.Uvarint(b)
			if n <= 0 {
				return nil, malformed
			}
			b = b[n:]
		case 1, 5:
			width := 8
			if f.wire == 5 {
				width = 4
			}
			if len(b) < width {
				return nil, malformed
			}
			b = b[width:]
		case 2:
			length, n := binary.Uvarint(b)
			if n <= 0 || length > uint64(len(b)-n) {
				return nil, malformed
			}
			b = b[n:]
			f.data = b[:length]
			b = b[length:]
		default:
			return nil, malformed
		}
		if len(out[id]) != 0 {
			allow := false
			for _, i := range repeated {
				if i == id {
					allow = true
				}
			}
			if !allow || f.wire != 2 {
				return nil, malformed
			}
		}
		out[id] = append(out[id], f)
	}
	return out, nil
}
func (f fields) num(id uint64) uint64 {
	if len(f[id]) == 0 {
		return 0
	}
	if f[id][0].wire != 0 {
		return ^uint64(0)
	}
	return f[id][0].value
}
func (f fields) get(id uint64) []byte {
	if len(f[id]) != 1 || f[id][0].wire != 2 {
		return nil
	}
	return f[id][0].data
}
func (f fields) str(id uint64) string { return string(f.get(id)) }
func frame(b []byte) []byte {
	return append(binary.BigEndian.AppendUint32([]byte{0}, uint32(len(b))), b...)
}

type rpcStream struct {
	writer *io.PipeWriter
	resp   *http.Response
	ready  chan error
	cancel context.CancelFunc
}

func (s *rpcStream) close() {
	s.cancel()
	if s.writer != nil {
		s.writer.Close()
	}
	if s.ready != nil {
		<-s.ready
		s.ready = nil
	}
	if s.resp != nil {
		s.resp.Body.Close()
	}
}
func (s *rpcStream) send(p packet) error {
	if len(p) > maxRecord {
		return malformed
	}
	_, err := s.writer.Write(frame(p))
	return err
}
func (s *rpcStream) read() ([]byte, error) {
	if s.ready != nil {
		err := <-s.ready
		s.ready = nil
		if err != nil {
			return nil, errors.New("Dragon TLS/HTTP2 exchange failed")
		}
		if s.resp.StatusCode != 200 || s.resp.ProtoMajor != 2 || s.resp.Header.Get("Content-Type") != "application/grpc" {
			return nil, errors.New("unexpected Dragon RPC response")
		}
	}
	var hdr [5]byte
	if _, err := io.ReadFull(s.resp.Body, hdr[:]); err != nil {
		if err != io.EOF {
			return nil, errors.New("Dragon stream interrupted")
		}
		v := s.resp.Trailer.Get("Grpc-Status")
		if v == "" {
			v = s.resp.Header.Get("Grpc-Status")
		}
		code, e := strconv.Atoi(v)
		if e != nil {
			return nil, errors.New("missing Dragon RPC status")
		}
		if code != 0 {
			// Only a fixed local category may enter diagnostics. Server messages
			// can include identifiers and certificate material.
			detail := s.resp.Trailer.Get("Grpc-Message")
			if detail == "" {
				detail = s.resp.Header.Get("Grpc-Message")
			}
			category := "unspecified"
			for _, word := range []string{"nonce", "commitment", "hostname", "fingerprint", "address", "certificate", "csr", "approval", "profile", "version", "join", "capability", "capabilities", "protocol", "lineage", "epoch", "feed", "position", "snapshot", "primary", "client", "upgrade", "compatible", "supported", "required", "mismatch"} {
				if strings.Contains(strings.ToLower(detail), word) {
					category = word
					break
				}
			}
			return nil, fmt.Errorf("Dragon RPC refused (status %d, %s)", code, category)
		}
		return nil, io.EOF
	}
	return readRecord(hdr, s.resp.Body)
}

func readRecord(hdr [5]byte, r io.Reader) ([]byte, error) {
	size := binary.BigEndian.Uint32(hdr[1:])
	if hdr[0] != 0 || size > maxRecord {
		return nil, malformed
	}
	data := make([]byte, size)
	if _, err := io.ReadFull(r, data); err != nil {
		return nil, malformed
	}
	return data, nil
}

type endpoint struct {
	addr      string
	leaf      *x509.Certificate
	local     netip.Addr
	transport *http.Transport
	member    *memberTLS
}

type memberTLS struct {
	client, server tls.Certificate
	roots          *x509.CertPool
}

func makeTransport(tlsConfig *tls.Config) *http.Transport {
	protocols := new(http.Protocols)
	protocols.SetHTTP2(true)
	return &http.Transport{Protocols: protocols, TLSClientConfig: tlsConfig,
		TLSHandshakeTimeout: 5 * time.Second, MaxResponseHeaderBytes: 16384, MaxConnsPerHost: 2,
		DisableCompression: true, IdleConnTimeout: 20 * time.Second,
		DialContext: (&net.Dialer{Timeout: 5 * time.Second, KeepAlive: 15 * time.Second}).DialContext}
}
func private(s string) (netip.Addr, error) {
	a, err := netip.ParseAddr(s)
	if err != nil || !a.Is4() || (!a.IsPrivate() && !a.IsLoopback()) {
		return netip.Addr{}, errors.New("use a numeric private IPv4 address")
	}
	return a, nil
}

// Discovery learns an untrusted public leaf, without sending any application
// data or client identity. Lock the entire bootstrap exchange to those bytes.
// Only a matched, attended comparison and verified issued chain confer trust.
func discover(ctx context.Context, addr string) (*endpoint, error) {
	host, _, err := net.SplitHostPort(addr)
	if err != nil {
		return nil, err
	}
	if _, err = private(host); err != nil {
		return nil, err
	}
	d := tls.Dialer{NetDialer: &net.Dialer{Timeout: 5 * time.Second}, Config: &tls.Config{
		MinVersion: tls.VersionTLS12, NextProtos: []string{"h2"},
		InsecureSkipVerify: true, // untrusted public certificate collection only
		VerifyConnection: func(cs tls.ConnectionState) error {
			if cs.NegotiatedProtocol != "h2" || len(cs.PeerCertificates) == 0 {
				return errors.New("expected Dragon TLS with h2")
			}
			leaf := cs.PeerCertificates[0]
			if leaf.IsCA || time.Now().Before(leaf.NotBefore) || time.Now().After(leaf.NotAfter) {
				return errors.New("unusable discovery certificate")
			}
			return leaf.VerifyHostname(host)
		},
	}}
	c, err := d.DialContext(ctx, "tcp", addr)
	if err != nil {
		return nil, errors.New("Dragon discovery TLS failed")
	}
	defer c.Close()
	leaf := c.(*tls.Conn).ConnectionState().PeerCertificates[0]
	roots := x509.NewCertPool()
	roots.AddCert(leaf)
	transport := makeTransport(&tls.Config{ServerName: host, RootCAs: roots, MinVersion: tls.VersionTLS12,
		VerifyConnection: func(cs tls.ConnectionState) error {
			if len(cs.PeerCertificates) == 0 || !bytes.Equal(cs.PeerCertificates[0].Raw, leaf.Raw) {
				return errors.New("Dragon identity changed")
			}
			return nil
		}})
	return &endpoint{addr: addr, leaf: leaf, local: c.LocalAddr().(*net.TCPAddr).AddrPort().Addr().Unmap(), transport: transport}, nil
}
func (e *endpoint) open(ctx context.Context, path string, first packet, duplex bool) (*rpcStream, error) {
	ctx, cancel := context.WithCancel(ctx)
	s := &rpcStream{cancel: cancel, ready: make(chan error, 1)}
	var body io.Reader = bytes.NewReader(frame(first))
	if duplex {
		pr, pw := io.Pipe()
		body = pr
		s.writer = pw
		context.AfterFunc(ctx, func() { pr.CloseWithError(ctx.Err()) })
	}
	req, err := http.NewRequestWithContext(ctx, http.MethodPost, "https://"+e.addr+path, body)
	if err != nil {
		cancel()
		return nil, err
	}
	req.Header.Set("Content-Type", "application/grpc")
	req.Header.Set("Te", "trailers")
	req.Header.Set("User-Agent", "SynergyWebOS/dragon-peer")
	ready := s.ready
	go func() {
		var err error
		s.resp, err = e.transport.RoundTrip(req)
		ready <- err
	}()
	if duplex {
		if err := s.send(first); err != nil {
			s.close()
			return nil, errors.New("Dragon stream unavailable")
		}
	}
	return s, nil
}
func (e *endpoint) unary(ctx context.Context, path string, req packet) ([]byte, error) {
	s, err := e.open(ctx, path, req, false)
	if err != nil {
		return nil, err
	}
	defer s.close()
	b, err := s.read()
	if err != nil {
		return nil, err
	}
	if _, err = s.read(); err != io.EOF {
		if err == nil {
			return nil, malformed
		}
		return nil, err
	}
	return b, nil
}

type cluster struct{ host, id string }

func (e *endpoint) primary(ctx context.Context) (cluster, error) {
	b, err := e.unary(ctx, bootstrap+"GetClusterInfo", nil)
	if err != nil {
		return cluster{}, err
	}
	f, err := parse(b)
	if err != nil || f.num(1) != 1 || f.str(4) != "primary" || !validName(f.str(2)) || len(f.get(3)) == 0 || len(f.get(3)) > 128 {
		return cluster{}, errors.New("expected a Dragon protocol 1 primary with a profile")
	}
	return cluster{f.str(2), f.str(3)}, nil
}
func (e *endpoint) fingerprint() [32]byte { return sha256.Sum256(e.leaf.Raw) }
