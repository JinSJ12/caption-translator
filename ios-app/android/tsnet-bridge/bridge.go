// Package tsnetbridge lets this app join a Tailscale tailnet from inside its own process
// (tsnet's "userspace" networking mode), without android.net.VpnService and without the
// system "connection request" VPN dialog. It only proxies TCP bytes between a local port
// and the tailnet; the existing WebSocket code (HostServer.kt on the host side,
// CaptionClient.kt on the participant side) never has to change — it just talks to
// 127.0.0.1 instead of a LAN IP.
//
// Built for `gomobile bind -target=android`, so every exported function here is
// deliberately restricted to gomobile's supported parameter/return types (string, int,
// bool, error) - no custom structs or interfaces cross the Kotlin/Go boundary. Decoding
// the "참가 코드" (participant code) JSON happens in Kotlin (ParticipantCode.kt), not here,
// so this package stays a thin networking layer.
//
// Builds and binds cleanly in CI (android.yml's tsnet-bridge job). On a real device,
// Start failed with "route ip+net: netlinkrib: permission denied" until the
// tailscale.com/feature/androidbin import below was added - not yet re-confirmed on a
// device after that fix.
package tsnetbridge

import (
	"context"
	"fmt"
	"io"
	"net"
	"strconv"
	"sync"

	"tailscale.com/tsnet"

	// Android (API 29+, untrusted_app) doesn't let an ordinary app UID bind a
	// NETLINK_ROUTE socket, which is how Go's net.Interfaces()/net.InterfaceAddrs()
	// normally enumerate interfaces - tsnet.Server.Start fails outright with
	// "route ip+net: netlinkrib: permission denied" without this. This blank
	// import registers tsnet's netmon fallback (an outbound-UDP-probe-based
	// synthetic interface) for exactly that case. See
	// https://github.com/tailscale/tailscale/issues/9836 and
	// https://github.com/tailscale/tailscale/issues/17311.
	_ "tailscale.com/feature/androidbin"
)

var (
	mu   sync.Mutex
	srv  *tsnet.Server
	fwds []io.Closer // listeners started by ForwardInbound/ForwardOutbound
)

// Start joins the tailnet if not already joined (calling it again while running is a
// no-op). hostname is this device's advertised Tailscale hostname - the literal
// "caption-host" for a host device, or left empty for a participant (Tailscale picks a
// default). stateDir must be a writable, app-private directory; tsnet persists its
// identity there so the device does not have to rejoin on every app launch.
func Start(authKey string, hostname string, stateDir string) error {
	mu.Lock()
	defer mu.Unlock()
	if srv != nil {
		return nil
	}
	s := &tsnet.Server{
		Dir:      stateDir,
		Hostname: hostname,
		AuthKey:  authKey,
	}
	if _, err := s.Up(context.Background()); err != nil {
		s.Close()
		return fmt.Errorf("tsnet up: %w", err)
	}
	srv = s
	return nil
}

// Stop leaves the tailnet and closes any active port forwards. Safe to call when not
// running.
func Stop() {
	mu.Lock()
	defer mu.Unlock()
	stopForwardingLocked()
	if srv != nil {
		srv.Close()
		srv = nil
	}
}

// IsRunning reports whether Start has succeeded and Stop has not been called since.
func IsRunning() bool {
	mu.Lock()
	defer mu.Unlock()
	return srv != nil
}

// FindPeerIP looks up a tailnet peer by its advertised Tailscale hostname and returns its
// first Tailscale IPv4 address, or "" (with a nil error) if no such peer is currently
// known - not yet online, wrong hostname, or just not synced yet. Returns an error only
// if tsnet itself is not running or the status call fails.
func FindPeerIP(hostname string) (string, error) {
	mu.Lock()
	s := srv
	mu.Unlock()
	if s == nil {
		return "", fmt.Errorf("tsnet not started")
	}
	lc, err := s.LocalClient()
	if err != nil {
		return "", fmt.Errorf("local client: %w", err)
	}
	status, err := lc.Status(context.Background())
	if err != nil {
		return "", fmt.Errorf("status: %w", err)
	}
	for _, peer := range status.Peer {
		if peer.HostName != hostname {
			continue
		}
		for _, ip := range peer.TailscaleIPs {
			if ip.Is4() {
				return ip.String(), nil
			}
		}
	}
	return "", nil
}

// ForwardInbound is for the host device. It listens on the tailnet at tailscalePort and
// proxies every incoming connection to 127.0.0.1:localPort (the app's own HostServer, see
// HostServer.kt), so participants elsewhere on the tailnet reach the existing WebSocket
// server exactly as if it were on the same LAN.
func ForwardInbound(tailscalePort int, localPort int) error {
	mu.Lock()
	s := srv
	mu.Unlock()
	if s == nil {
		return fmt.Errorf("tsnet not started")
	}
	ln, err := s.Listen("tcp", ":"+strconv.Itoa(tailscalePort))
	if err != nil {
		return fmt.Errorf("tsnet listen: %w", err)
	}
	addForward(ln)
	go acceptLoop(ln, func() (net.Conn, error) {
		return net.Dial("tcp", "127.0.0.1:"+strconv.Itoa(localPort))
	})
	return nil
}

// ForwardOutbound is for a participant device. It listens on 127.0.0.1:localPort so the
// existing CaptionClient (see CaptionClient.kt) can connect to it exactly as if it were a
// plain LAN address, and for every connection dials out through the tailnet to
// remoteHost:remotePort (the host's tailnet address, from FindPeerIP).
func ForwardOutbound(localPort int, remoteHost string, remotePort int) error {
	mu.Lock()
	s := srv
	mu.Unlock()
	if s == nil {
		return fmt.Errorf("tsnet not started")
	}
	ln, err := net.Listen("tcp", "127.0.0.1:"+strconv.Itoa(localPort))
	if err != nil {
		return fmt.Errorf("local listen: %w", err)
	}
	addForward(ln)
	remoteAddr := net.JoinHostPort(remoteHost, strconv.Itoa(remotePort))
	go acceptLoop(ln, func() (net.Conn, error) {
		return s.Dial(context.Background(), "tcp", remoteAddr)
	})
	return nil
}

// StopForwarding closes every listener started by ForwardInbound/ForwardOutbound, without
// leaving the tailnet (Start/Stop are unaffected). ForwardInbound/ForwardOutbound can be
// called again afterwards.
func StopForwarding() {
	mu.Lock()
	defer mu.Unlock()
	stopForwardingLocked()
}

func stopForwardingLocked() {
	for _, c := range fwds {
		c.Close()
	}
	fwds = nil
}

func addForward(c io.Closer) {
	mu.Lock()
	fwds = append(fwds, c)
	mu.Unlock()
}

// acceptLoop accepts connections on ln until it is closed, proxying each one to whatever
// dial returns.
func acceptLoop(ln net.Listener, dial func() (net.Conn, error)) {
	for {
		conn, err := ln.Accept()
		if err != nil {
			return // listener closed (StopForwarding/Stop) or fatal accept error
		}
		go proxyConn(conn, dial)
	}
}

func proxyConn(conn net.Conn, dial func() (net.Conn, error)) {
	defer conn.Close()
	other, err := dial()
	if err != nil {
		return
	}
	defer other.Close()
	done := make(chan struct{}, 2)
	go func() {
		io.Copy(other, conn)
		done <- struct{}{}
	}()
	go func() {
		io.Copy(conn, other)
		done <- struct{}{}
	}()
	<-done
}
