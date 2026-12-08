package e2e

import (
	"bytes"
	"context"
	"encoding/json"
	"net/http"
	"os/exec"
	"path/filepath"
	"strings"
	"time"

	helmv2 "github.com/fluxcd/helm-controller/api/v2"
	. "github.com/onsi/ginkgo/v2"
	. "github.com/onsi/gomega"
	corev1 "k8s.io/api/core/v1"
	apiextensionsv1 "k8s.io/apiextensions-apiserver/pkg/apis/apiextensions/v1"
	apierrors "k8s.io/apimachinery/pkg/api/errors"
	k8sruntime "k8s.io/apimachinery/pkg/runtime"
	"k8s.io/client-go/tools/clientcmd"
	"k8s.io/client-go/util/homedir"
	"sigs.k8s.io/controller-runtime/pkg/client"

	"altinn.studio/app-chart/test/deploy"
	"altinn.studio/devenv/pkg/projectroot"
	"altinn.studio/devenv/pkg/runtimes/kind"
	"altinn.studio/operator/internal/fakes"
)

// The app secrets of v9 apps, from the service owner's vault to the file in the app's pod: the operator signs in to
// Entra ID and reads Key Vault with the Azure SDK, as in a runtime cluster, and the fakes answer as both. The apps run
// on this checkout's app chart, from the cluster's registry.
var _ = Describe("appsecretsync", Ordered, func() {
	const (
		namespace      = "default"
		appName        = "secrets-e2e"
		waitingAppName = "secrets-e2e-waiting"
		secretsFile    = "/mnt/altinn-runtime/app-secrets/secrets.json"
		vaultTimeout   = 4 * time.Minute
		changedFile    = `{"Section":{"Key":"changed-value-e2e"},"Shared":"shared-value-e2e"}`
	)

	var (
		k8s         client.Client
		contextName string
	)

	ctx := context.Background()

	vault := func(method, path string, body any) {
		GinkgoHelper()
		var data []byte
		if body != nil {
			var err error
			data, err = json.Marshal(body)
			Expect(err).NotTo(HaveOccurred())
		}
		request, err := http.NewRequestWithContext(ctx, method, "http://localhost:8020/fakes/test/keyvault/"+path,
			bytes.NewReader(data))
		Expect(err).NotTo(HaveOccurred())
		response, err := http.DefaultClient.Do(request)
		Expect(err).NotTo(HaveOccurred())
		Expect(response.Body.Close()).To(Succeed())
		Expect(response.StatusCode).To(Equal(http.StatusNoContent), "%s %s", method, path)
	}
	putSecret := func(name, value string) {
		GinkgoHelper()
		vault(http.MethodPut, "secrets/"+name, map[string]any{"value": value})
	}

	kubectl := func(args ...string) (string, error) {
		output, err := exec.CommandContext(ctx, "kubectl", append([]string{"--context", contextName}, args...)...).
			CombinedOutput()
		return string(output), err
	}

	apply := func(object client.Object) {
		GinkgoHelper()
		err := k8s.Create(ctx, object)
		if apierrors.IsAlreadyExists(err) {
			current, ok := object.DeepCopyObject().(client.Object)
			Expect(ok).To(BeTrue())
			Expect(k8s.Get(ctx, client.ObjectKeyFromObject(object), current)).To(Succeed())
			object.SetResourceVersion(current.GetResourceVersion())
			err = k8s.Update(ctx, object)
		}
		Expect(err).NotTo(HaveOccurred())
	}

	// helmRelease is the HelmRelease the deploy's renderer writes for a release of the app on runtime version 9, whose
	// app spec has the secrets setting, or none, so that the app reads only its own secrets. The app is the stand-in.
	helmRelease := func(name, secrets string) *helmv2.HelmRelease {
		GinkgoHelper()
		object, err := deploy.BuildRuntimeHelmRelease(deploy.App{
			Org: "ttd", Name: name, Environment: kind.AppsEnvironment,
			ImageLabels: map[string]string{
				"studio.altinn.app-runtime.version":       "9",
				"studio.altinn.forms-app.library.version": "9.0.0",
				"studio.altinn.app.spec": `{"apiVersion":"altinn.studio/v1","kind":"App","spec":{` + secrets +
					`"scaling":{"horizontal":{"single":{}}}}}`,
			},
		})
		Expect(err).NotTo(HaveOccurred())
		data, err := json.Marshal(object)
		Expect(err).NotTo(HaveOccurred())
		release := &helmv2.HelmRelease{}
		Expect(json.Unmarshal(data, release)).To(Succeed())
		// The operator's cluster runs without Linkerd and IPv6.
		var values map[string]any
		Expect(json.Unmarshal(release.Spec.Values.Raw, &values)).To(Succeed())
		image, ok := values["image"].(map[string]any)
		Expect(ok).To(BeTrue(), "the HelmRelease has no image")
		image["repository"], image["tag"], _ = strings.Cut(kind.AppStandInImage, ":")
		values["linkerd"] = map[string]any{"enabled": false}
		values["ipv6"] = map[string]any{"enabled": false}
		raw, err := json.Marshal(values)
		Expect(err).NotTo(HaveOccurred())
		release.Spec.Values = &apiextensionsv1.JSON{Raw: raw}
		return release
	}

	// runningPod is the name of the release's pod once it is ready.
	runningPod := func(release string) string {
		GinkgoHelper()
		var name string
		Eventually(func(g Gomega) {
			pods := &corev1.PodList{}
			g.Expect(k8s.List(ctx, pods, client.InNamespace(namespace),
				client.MatchingLabels{"app": release + "-deployment"})).To(Succeed())
			name = ""
			for _, pod := range pods.Items {
				for _, condition := range pod.Status.Conditions {
					if condition.Type == corev1.PodReady && condition.Status == corev1.ConditionTrue &&
						pod.DeletionTimestamp == nil {
						name = pod.Name
					}
				}
			}
			g.Expect(name).NotTo(BeEmpty(), "no ready pod of %s", release)
		}).WithTimeout(5 * time.Minute).WithPolling(2 * time.Second).Should(Succeed())
		return name
	}

	// noSecret tells whether the release has no Secret of app secrets.
	noSecret := func(release string) bool {
		err := k8s.Get(ctx, client.ObjectKey{Namespace: namespace, Name: release + "-deployment-app-secrets"},
			&corev1.Secret{})
		return apierrors.IsNotFound(err)
	}

	// file is the app secrets file in the release's pod.
	file := func(release string) string {
		GinkgoHelper()
		output, err := kubectl("-n", namespace, "exec", runningPod(release), "--", "cat", secretsFile)
		Expect(err).NotTo(HaveOccurred(), output)
		return output
	}

	BeforeAll(func() {
		projectRoot, err := projectroot.Find(projectroot.Marker)
		Expect(err).NotTo(HaveOccurred())
		runtime, err := kind.LoadCurrent(filepath.Join(projectRoot, ".cache"))
		Expect(err).NotTo(HaveOccurred())
		contextName = runtime.GetContextName()
		config, err := clientcmd.NewNonInteractiveDeferredLoadingClientConfig(
			&clientcmd.ClientConfigLoadingRules{ExplicitPath: filepath.Join(homedir.HomeDir(), ".kube", "config")},
			&clientcmd.ConfigOverrides{CurrentContext: contextName},
		).ClientConfig()
		Expect(err).NotTo(HaveOccurred())
		scheme := k8sruntime.NewScheme()
		Expect(corev1.AddToScheme(scheme)).To(Succeed())
		Expect(helmv2.AddToScheme(scheme)).To(Succeed())
		k8s, err = client.New(config, client.Options{Scheme: scheme})
		Expect(err).NotTo(HaveOccurred())

		By("finding the service principal of the service owner's vault, which the tester gives the cluster")
		installed := &corev1.Secret{}
		Expect(k8s.Get(ctx, client.ObjectKey{Namespace: namespace, Name: "altinn-appsettings-secret"},
			installed)).To(Succeed())
		var credential struct {
			KvSetting map[string]string `json:"kvSetting"`
		}
		Expect(json.Unmarshal(installed.Data["altinn-appsettings-secret.json"], &credential)).To(Succeed())
		Expect(credential.KvSetting).To(Equal(map[string]string{
			"SecretUri":    fakes.LocalKeyVaultURL,
			"TenantId":     fakes.LocalKeyVaultTenantID,
			"ClientId":     fakes.LocalKeyVaultClientID,
			"ClientSecret": fakes.LocalKeyVaultClientSecret,
		}), "the cluster's vault credential is not the fakes' service principal")

		By("putting the service owner's secrets in the vault")
		vault(http.MethodDelete, "list-error", nil)
		putSecret(appName+"--Section--Key", "own-value-e2e")
		putSecret(waitingAppName+"--Key", "waiting-value-e2e")
		putSecret("Shared", "shared-value-e2e")
		putSecret("Unlisted", "unlisted-value-e2e")
	})

	AfterAll(func() {
		for _, name := range []string{appName, waitingAppName} {
			release := helmRelease(name, "")
			Expect(client.IgnoreNotFound(k8s.Delete(ctx, release))).To(Succeed())
		}
		vault(http.MethodDelete, "list-error", nil)
	})

	It("writes a new app's secrets, which its pod reads from the runtime directory", func() {
		release := helmRelease(appName, `"secrets":{"names":["Shared","Missing"]},`)
		apply(release)

		// The latest listing can be up to a poll interval old, so the Secret may first lack the secrets put just before
		// the deploy.
		Eventually(func() string { return file("ttd-" + appName) }).
			WithTimeout(vaultTimeout).WithPolling(10 * time.Second).
			Should(MatchJSON(`{"Section":{"Key":"own-value-e2e"},"Shared":"shared-value-e2e"}`))

		secret := &corev1.Secret{}
		Expect(k8s.Get(ctx, client.ObjectKey{Namespace: namespace, Name: "ttd-" + appName + "-deployment-app-secrets"},
			secret)).To(Succeed())
		Expect(secret.OwnerReferences).To(HaveLen(1))
		Expect(secret.OwnerReferences[0].Kind).To(Equal("HelmRelease"))
		Expect(secret.OwnerReferences[0].Name).To(Equal(release.Name))

		By("reporting the listed name the vault does not have, without any value, in the operator's log")
		Eventually(func(g Gomega) {
			logs, err := kubectl("-n", "runtime-operator", "logs", "deployment/operator-controller-manager",
				"--since=10m")
			g.Expect(err).NotTo(HaveOccurred())
			g.Expect(logs).To(ContainSubstring("the app lists secrets its vault does not have"))
			g.Expect(logs).To(ContainSubstring("Missing"))
			for _, value := range []string{"own-value-e2e", "shared-value-e2e", "unlisted-value-e2e",
				fakes.LocalKeyVaultClientSecret} {
				g.Expect(logs).NotTo(ContainSubstring(value))
			}
		}).WithTimeout(time.Minute).Should(Succeed())
	})

	It("gives the running app a value changed in the vault", func() {
		putSecret(appName+"--Section--Key", "changed-value-e2e")

		Eventually(func() string { return file("ttd-" + appName) }).
			WithTimeout(vaultTimeout).WithPolling(10 * time.Second).
			Should(MatchJSON(changedFile))
	})

	It("keeps the Secrets while the vault does not answer, and a new app waits for its own", func() {
		// The kubelet keeps a pod's files when their Secret goes, so the existing app's Secret is checked through
		// the API: the same object, with the same file.
		existingKey := client.ObjectKey{Namespace: namespace, Name: "ttd-" + appName + "-deployment-app-secrets"}
		existing := &corev1.Secret{}
		Expect(k8s.Get(ctx, existingKey, existing)).To(Succeed())
		existingKept := func(g Gomega) {
			current := &corev1.Secret{}
			g.Expect(k8s.Get(ctx, existingKey, current)).To(Succeed())
			g.Expect(current.UID).To(Equal(existing.UID))
			g.Expect(current.Data).To(Equal(existing.Data))
		}
		outage := time.Now().UTC().Format(time.RFC3339)
		vault(http.MethodPut, "list-error", map[string]any{"status": http.StatusServiceUnavailable})
		putSecret(appName+"--Section--Key", "unseen-value-e2e")

		// Until the operator lists the vault again, a deploy gets the listing from before the outage.
		By("deploying the new app once the operator has failed to list the vault")
		Eventually(func(g Gomega) {
			logs, err := kubectl("-n", "runtime-operator", "logs", "deployment/operator-controller-manager",
				"--since-time="+outage)
			g.Expect(err).NotTo(HaveOccurred())
			g.Expect(logs).To(ContainSubstring("appsecretsync_vault"))
			g.Expect(logs).To(ContainSubstring("vault_unreachable"))
		}).WithTimeout(2 * time.Minute).WithPolling(5 * time.Second).Should(Succeed())
		apply(helmRelease(waitingAppName, ""))
		release := "ttd-" + waitingAppName

		By("starting no pod of the new app, which waits for its Secret")
		Eventually(func(g Gomega) {
			events := &corev1.EventList{}
			g.Expect(k8s.List(ctx, events, client.InNamespace(namespace))).To(Succeed())
			found := false
			for _, event := range events.Items {
				if event.Reason == "FailedMount" &&
					strings.HasPrefix(event.InvolvedObject.Name, release+"-deployment") &&
					strings.Contains(event.Message, release+"-deployment-app-secrets") {
					found = true
				}
			}
			g.Expect(found).To(BeTrue(), "no FailedMount event for the app's Secret")
		}).WithTimeout(3 * time.Minute).WithPolling(5 * time.Second).Should(Succeed())
		Consistently(func(g Gomega) {
			g.Expect(noSecret(release)).To(BeTrue(), "the new app got a Secret while the vault did not answer")
			existingKept(g)
		}).WithTimeout(90 * time.Second).WithPolling(5 * time.Second).Should(Succeed())
		Expect(file("ttd-" + appName)).To(MatchJSON(changedFile))

		By("starting the new app once the vault answers again")
		vault(http.MethodDelete, "list-error", nil)
		Eventually(func() string { return file(release) }).
			WithTimeout(vaultTimeout).WithPolling(10 * time.Second).
			Should(MatchJSON(`{"Key":"waiting-value-e2e"}`))
	})

	It("removes an app's Secret with the app", func() {
		release := helmRelease(appName, "")
		Expect(k8s.Delete(ctx, release)).To(Succeed())

		Eventually(func() bool { return noSecret("ttd-" + appName) }).
			WithTimeout(3 * time.Minute).WithPolling(5 * time.Second).Should(BeTrue())
	})
})
