package containerclient_test

import (
	"context"
	"errors"
	"testing"

	"altinn.studio/devenv/pkg/container"
	"altinn.studio/devenv/pkg/container/mock"
	"altinn.studio/studioctl/internal/containerclient"
)

var errUnreachable = errors.New("runtime unreachable")

type countingClient struct {
	*mock.Client

	closes int
}

func (c *countingClient) Close() error {
	c.closes++
	return nil
}

func TestShared_ConnectsOnceAndOwnsClose(t *testing.T) {
	t.Parallel()

	client := &countingClient{Client: mock.New()}
	connects := 0
	shared := containerclient.NewShared(func(context.Context) (container.ContainerClient, error) {
		connects++
		return client, nil
	})

	for range 3 {
		got, err := shared.Client(t.Context())
		if err != nil {
			t.Fatalf("Client() error = %v", err)
		}
		if err := got.Close(); err != nil {
			t.Fatalf("borrowed Close() error = %v", err)
		}
	}
	if connects != 1 {
		t.Fatalf("connects = %d, want 1", connects)
	}
	if client.closes != 0 {
		t.Fatalf("closes after callers closed = %d, want 0", client.closes)
	}

	if err := shared.Close(); err != nil {
		t.Fatalf("Close() error = %v", err)
	}
	if err := shared.Close(); err != nil {
		t.Fatalf("second Close() error = %v", err)
	}
	if client.closes != 1 {
		t.Fatalf("closes = %d, want 1", client.closes)
	}
}

func TestShared_RetriesFailedConnect(t *testing.T) {
	t.Parallel()

	connects := 0
	shared := containerclient.NewShared(func(context.Context) (container.ContainerClient, error) {
		connects++
		if connects == 1 {
			return nil, errUnreachable
		}
		return mock.New(), nil
	})

	if _, err := shared.Client(t.Context()); !errors.Is(err, errUnreachable) {
		t.Fatalf("first Client() error = %v, want %v", err, errUnreachable)
	}
	if _, err := shared.Client(t.Context()); err != nil {
		t.Fatalf("second Client() error = %v", err)
	}
	if connects != 2 {
		t.Fatalf("connects = %d, want 2", connects)
	}
}

func TestShared_CloseWithoutClient(t *testing.T) {
	t.Parallel()

	shared := containerclient.NewShared(func(context.Context) (container.ContainerClient, error) {
		t.Fatal("Close connected")
		return nil, errUnreachable
	})
	if err := shared.Close(); err != nil {
		t.Fatalf("Close() error = %v", err)
	}
}
