// Package containerclient gives a studioctl process one connection to the container runtime.
//
// Connecting is the expensive part of most container checks: detecting the runtime and negotiating its API takes
// tens to hundreds of milliseconds, where inspecting a container takes about one. A command that checks several
// things, such as `run`, asks the one client the process shares instead of connecting for each check.
package containerclient

import (
	"context"
	"fmt"
	"sync"

	"altinn.studio/devenv/pkg/container"
)

// Connect returns a client for the container runtime. The caller closes it.
type Connect func(context.Context) (container.ContainerClient, error)

// Shared connects to the container runtime on first use and hands every later caller the same client.
type Shared struct {
	connect Connect
	client  container.ContainerClient
	mu      sync.Mutex
}

// NewShared returns a Shared that connects with connect.
func NewShared(connect Connect) *Shared {
	return &Shared{connect: connect, client: nil, mu: sync.Mutex{}}
}

// Client returns the process's client, connecting on first use. It does not remember a failed connect, so a later
// caller with a longer deadline tries again. Calls are serialized: a caller waits for a connect already under way,
// past its own deadline if need be. Closing the returned client does nothing; the owner of the Shared closes it with
// Close.
func (s *Shared) Client(ctx context.Context) (container.ContainerClient, error) {
	s.mu.Lock()
	defer s.mu.Unlock()
	if s.client == nil {
		client, err := s.connect(ctx)
		if err != nil {
			return nil, err
		}
		s.client = client
	}
	return borrowed{ContainerClient: s.client}, nil
}

// Close closes the client, if Client connected one.
func (s *Shared) Close() error {
	s.mu.Lock()
	defer s.mu.Unlock()
	if s.client == nil {
		return nil
	}
	err := s.client.Close()
	s.client = nil
	if err != nil {
		return fmt.Errorf("close container client: %w", err)
	}
	return nil
}

// borrowed is the shared client as a caller sees it: the caller's Close leaves it open for the next caller.
type borrowed struct {
	container.ContainerClient
}

func (borrowed) Close() error { return nil }
