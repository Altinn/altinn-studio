# Sandbox node

`sandbox-node` prepares the nodes that run Sandbox workloads, so that Sandbox coordinators can share a large node
without running as privileged containers. It mounts the node's local NVMe disks as one reflink-enabled XFS array at
`/var/lib/altinn/sandbox`, and offers `/dev/kvm` to Pods as the Kubernetes extended resource
`devices.altinn.studio/kvm`. It registers with kubelet only when both succeed.

The resource's 32 slots are scheduler capacity, not separate devices. Every slot gives a Pod the same shared `/dev/kvm`.
Each coordinator requests one slot and creates one Sandbox. The slots are set high enough that CPU and memory requests
limit how many Sandboxes fit on a node.

Nothing limits the disk the Sandboxes share. Their root filesystems are on the array at `/var/lib/altinn/sandbox`,
outside the Pods' `ephemeral-storage`. On the `Standard_D32ds_v6` Sandbox pool the array holds 1,760 GiB, so the
Sandboxes that fit on a node by their CPU requests must have root filesystems that add up to well below that, with
room for the image cache. A full array fails every Sandbox on the node.

Kubernetes does not give `sandbox-node` the device itself, so it cannot check that KVM works. Before the runner
workload is enabled on a pool, a smoke-test Pod that requests a slot must run `KVM_GET_API_VERSION` and
`KVM_CREATE_VM`.
