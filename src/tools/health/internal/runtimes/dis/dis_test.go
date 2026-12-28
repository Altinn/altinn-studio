package dis_test

import (
	"os"
	"path/filepath"
	"slices"
	"testing"

	"altinn.studio/runtime-health/internal/runtimes/dis"
)

const kubeconfig = `apiVersion: v1
kind: Config
clusters:
- name: brg-tt02-aks
  cluster:
    server: https://brg-tt02.example.test
- name: ttd-at22-aks
  cluster:
    server: https://ttd-at22.example.test
- name: nav-tt02-aks
  cluster:
    server: https://nav-tt02.example.test
contexts:
- name: brg-tt02-aks
  context:
    cluster: brg-tt02-aks
    user: clusterUser_altinnapps-brg-tt02-rg_brg-tt02-aks
- name: ttd-at22-aks
  context:
    cluster: ttd-at22-aks
    user: clusterUser_ttd-at22-aks-rg_ttd-at22-aks
- name: nav-tt02-aks
  context:
    cluster: nav-tt02-aks
    user: unmanaged-user
users:
- name: clusterUser_altinnapps-brg-tt02-rg_brg-tt02-aks
  user:
    token: token
- name: clusterUser_ttd-at22-aks-rg_ttd-at22-aks
  user:
    token: token
- name: unmanaged-user
  user:
    token: token
`

func TestListFromContextFindsClustersInEitherResourceGroup(t *testing.T) {
	home := t.TempDir()
	if err := os.Mkdir(filepath.Join(home, ".kube"), 0o700); err != nil {
		t.Fatalf("create the kubeconfig directory: %v", err)
	}
	if err := os.WriteFile(filepath.Join(home, ".kube", "config"), []byte(kubeconfig), 0o600); err != nil {
		t.Fatalf("write kubeconfig: %v", err)
	}
	t.Setenv("HOME", home)

	runtimes, err := dis.ListFromContext([]string{"at22", "tt02"}, "")
	if err != nil {
		t.Fatalf("ListFromContext() error = %v", err)
	}

	names := make([]string, 0, len(runtimes))
	for _, runtime := range runtimes {
		names = append(names, runtime.GetName())
	}
	slices.Sort(names)
	if want := []string{"brg-tt02-aks", "ttd-at22-aks"}; !slices.Equal(names, want) {
		t.Fatalf("ListFromContext() = %v, want %v", names, want)
	}
}
