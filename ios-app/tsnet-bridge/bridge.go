// Package bridge embeds Tailscale in userspace-networking mode (tsnet) so the
// iOS app can reach a tailnet peer without a Network Extension / VPN entitlement.
// gomobile binds this package into Tsnet.xcframework; see ios-app/project.yml.
//
// Shape: tsnet's Listen()/Dial() work on a virtual netstack the OS knows nothing
// about, while the app's existing WebSocket server (Swifter) and client
// (URLSessionWebSocketTask) only speak to real OS sockets. The two Forward*
// functions bridge that gap with a plain TCP relay, so neither Swift side needs
// to change: the host's Swifter server keeps listening on 127.0.0.1, and the
// client keeps dialing a "server address" — just a loopback port instead of a
// LAN IP.
package bridge

import (
	"context"
	"fmt"
	"io"
	"net"
	"strings"
	"sync"

	"tailscale.com/tsnet"
)

var (
	mu      sync.Mutex
	srv     *tsnet.Server
	cancels []context.CancelFunc
)

// Start joins the tailnet in userspace mode using authKey (from the host's
// Tailscale admin console) and returns the Tailscale IP assigned to this
// device. stateDir must be a writable, persistent directory unique to this
// app (so re-joining isn't required on every launch); hostname is how this
// device appears to peers (FindPeerIP looks peers up by this name).
func Start(stateDir, hostname, authKey string) (string, error) {
	mu.Lock()
	defer mu.Unlock()
	if srv != nil {
		return "", fmt.Errorf("tsnet already started")
	}

	s := &tsnet.Server{
		Dir:      stateDir,
		Hostname: hostname,
		AuthKey:  authKey,
	}
	if err := s.Start(); err != nil {
		return "", err
	}

	lc, err := s.LocalClient()
	if err != nil {
		s.Close()
		return "", err
	}
	status, err := lc.Status(context.Background())
	if err != nil {
		s.Close()
		return "", err
	}
	if status.Self == nil || len(status.Self.TailscaleIPs) == 0 {
		s.Close()
		return "", fmt.Errorf("joined tailnet but no Tailscale IP was assigned yet")
	}

	srv = s
	return status.Self.TailscaleIPs[0].String(), nil
}

// Stop tears down every forwarder and leaves the tailnet.
func Stop() {
	mu.Lock()
	defer mu.Unlock()
	for _, cancel := range cancels {
		cancel()
	}
	cancels = nil
	if srv != nil {
		srv.Close()
		srv = nil
	}
}

// IsRunning reports whether Start has succeeded and Stop hasn't been called since.
func IsRunning() bool {
	mu.Lock()
	defer mu.Unlock()
	return srv != nil
}

// FindPeerIP looks up a tailnet peer by the hostname it joined with (see
// Start's hostname parameter on that peer's device) and returns its Tailscale
// IP. Used by a participant's device to find the host without being told an
// IP address.
func FindPeerIP(peerHostname string) (string, error) {
	s, err := currentServer()
	if err != nil {
		return "", err
	}
	lc, err := s.LocalClient()
	if err != nil {
		return "", err
	}
	status, err := lc.Status(context.Background())
	if err != nil {
		return "", err
	}
	for _, peer := range status.Peer {
		if strings.EqualFold(peer.HostName, peerHostname) && len(peer.TailscaleIPs) > 0 {
			return peer.TailscaleIPs[0].String(), nil
		}
	}
	return "", fmt.Errorf("peer %q not found on tailnet yet", peerHostname)
}

// ForwardInbound accepts connections arriving over the tailnet on tsnetPort
// and relays each one to 127.0.0.1:localPort, where the existing Swifter
// HTTP/WebSocket server (HostServer.swift) is already listening unmodified.
// Call this on the host device after Start succeeds.
func ForwardInbound(tsnetPort int, localPort int) error {
	s, err := currentServer()
	if err != nil {
		return err
	}
	ln, err := s.Listen("tcp", fmt.Sprintf(":%d", tsnetPort))
	if err != nil {
		return err
	}
	registerCancel(func() { ln.Close() })

	localAddr := fmt.Sprintf("127.0.0.1:%d", localPort)
	go func() {
		for {
			conn, err := ln.Accept()
			if err != nil {
				return
			}
			go relayToLocal(conn, localAddr)
		}
	}()
	return nil
}

// ForwardOutbound opens 127.0.0.1:localPort and relays each connection made
// to it into the tailnet, to remoteAddr ("100.x.y.z:port" or "host:port").
// Call this on a participant's device; CaptionClient.swift then connects to
// ws://127.0.0.1:<localPort> instead of a LAN IP it was given manually.
func ForwardOutbound(localPort int, remoteAddr string) error {
	s, err := currentServer()
	if err != nil {
		return err
	}
	ln, err := net.Listen("tcp", fmt.Sprintf("127.0.0.1:%d", localPort))
	if err != nil {
		return err
	}
	registerCancel(func() { ln.Close() })

	go func() {
		for {
			conn, err := ln.Accept()
			if err != nil {
				return
			}
			go func(local net.Conn) {
				remote, err := s.Dial(context.Background(), "tcp", remoteAddr)
				if err != nil {
					local.Close()
					return
				}
				pipe(local, remote)
			}(conn)
		}
	}()
	return nil
}

func currentServer() (*tsnet.Server, error) {
	mu.Lock()
	defer mu.Unlock()
	if srv == nil {
		return nil, fmt.Errorf("tsnet not started")
	}
	return srv, nil
}

func registerCancel(stop func()) {
	mu.Lock()
	defer mu.Unlock()
	_, cancel := context.WithCancel(context.Background())
	cancels = append(cancels, func() { cancel(); stop() })
}

func relayToLocal(remote net.Conn, localAddr string) {
	local, err := net.Dial("tcp", localAddr)
	if err != nil {
		remote.Close()
		return
	}
	pipe(remote, local)
}

func pipe(a, b net.Conn) {
	defer a.Close()
	defer b.Close()
	done := make(chan struct{}, 2)
	go func() { io.Copy(a, b); done <- struct{}{} }()
	go func() { io.Copy(b, a); done <- struct{}{} }()
	<-done
}
