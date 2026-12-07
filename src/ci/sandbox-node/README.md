# Sandbox node

`sandbox-node` prepares the nodes that run Sandbox workloads, so that Sandbox coordinators can share a large node
without running as privileged containers. It mounts the node's local NVMe disks as one reflink-enabled XFS array at
`/var/lib/altinn/sandbox`, and offers `/dev/kvm` to Pods as the Kubernetes extended resource
`devices.altinn.studio/kvm`. It registers with kubelet only when both succeed.

The resource's 32 slots are scheduler capacity, not separate devices: every slot gives a Pod the same shared
`/dev/kvm`, and CPU and memory requests limit how many Sandboxes fit on a node. The scheduler does not count the
Sandboxes' root filesystems, which share the array, so keep their total on a node well below its size.

Kubernetes does not give `sandbox-node` the device itself, so it cannot check that KVM works. Before the runner
workload is enabled on a pool, a smoke-test Pod that requests a slot must run `KVM_GET_API_VERSION` and
`KVM_CREATE_VM`.
