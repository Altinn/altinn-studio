# Maintaining the operator

Run the commands on this page from `src/Runtime/operator`, except when creating a separate project for the Kubebuilder comparison.

## Update the Maskinporten API models

The Go models for Maskinporten's self-service API are written by hand. Follow these steps when the API changes.

1. Download the [specification](https://api.samarbeid.digdir.dev/v3/api-docs/altinn-admin) to
   [`schemas/spec.json`](../schemas/spec.json).
2. Update the models and the client in [`internal/maskinporten`](../internal/maskinporten).
3. Update the fakes in [`internal/fakes`](../internal/fakes).

The [Swagger UI](https://api.samarbeid.digdir.dev/swagger-ui/index.html) and the
[API documentation](https://docs.digdir.no/docs/idporten/oidc/oidc_api_admin.html) describe the API.

## Upgrade Kubebuilder

Follow these steps when Kubebuilder releases a new major version.

1. Upgrade the Kubebuilder CLI.
2. Scaffold a new project with one of our CRDs in an empty directory.

    ```sh
    kubebuilder init --domain altinn.studio --repo altinn.studio/operator --project-name operator
    kubebuilder create api --group resources --version v1alpha1 --kind MaskinportenClient
    make manifests
    ```

3. Compare the new project with this one, and look for hard-coded versions.
4. Run the build, test, and lint targets in the [Makefile](../Makefile).

## Renew the operator's Maskinporten credentials

The operator's client is named `altinn_apps_supplier_client` in Maskinporten's self-service UI.
Its ID and JWK are stored in the environment's Azure Key Vault. The operator rereads them, so it does not need a
restart when they change.

Follow these steps to renew the JWK or to set up the client in a new environment.

1. Sign in with `az login` to an account that can read and update secrets in the environment's Key Vault.
2. If the environment is new, create the client in the self-service UI.
3. Create a JWK. The command prints the private JWK first and then the public JWK. The certificate expires after a
   year unless you set `-not-after`. The default signing algorithm is `RS512`. For a client that signs with
   `RS256`, pass `-alg RS256` to set the algorithm on both JWKs and sign the certificate with SHA-256.

    ```sh
    go run cmd/utils/main.go create jwk -cert-org Digdir -cert-cn altinn_studio_operator_supplier_client
    ```

4. Add the public JWK to the client in the self-service UI.
5. Write the client ID and the private JWK to Key Vault. Replace the placeholders in this command with the environment, client ID, and private JWK JSON.
   To replace existing credentials, add `-force`.

    ```sh
    go run cmd/utils/main.go init env -env '<env>' -client-id '<client-id>' -jwk '<private-jwk-json>'
    ```

6. In Key Vault, set the secrets' expiry date to the certificate's expiry date.

## Recover an app whose Maskinporten client was deleted

The operator manages each app's client in Maskinporten's self-service UI, and the client's description says not to
edit or delete it. If a client is deleted anyway, every reconcile of the app's `MaskinportenClient` fails with
`maskinporten client not found`, and the app can't get Maskinporten tokens.

Remove the operator's settings from the app's Secret. The next reconcile creates a new client and writes its
credentials to the Secret. Replace `<namespace>` with the app's namespace, and `<secret>` with the Secret's name,
such as `ttd-myapp-deployment-secrets`.

```sh
kubectl -n '<namespace>' patch secret '<secret>' --type=json \
  -p '[{"op":"remove","path":"/data/maskinporten-settings.json"}]'
```

The operator retries the failed reconcile within 20 minutes, and the `MaskinportenClient`'s `Ready` condition
turns true once the new client is set up.

## Test the operator's Maskinporten client

Follow these steps to test the client against the API.

1. Sign in with `az login` to an account that can read the environment's Key Vault.
2. Write an `<env>.env` file with the settings from `config/<env>/operator-config-patch.yaml`. Use the format of
   [`localtest.env`](../localtest.env).
3. Request the client list with the following command. Replace `<env>` with the environment used in the filename.

    ```sh
    go run cmd/utils/main.go get clients -env '<env>' -pretty
    ```

The command authenticates with the credentials from Key Vault and prints the client list as JSON.

## Fix an app whose secrets the operator cannot write

The operator writes each v9 app's secrets from the service owner's vault into the Secret
`<org>-<app>-deployment-app-secrets`. While the cluster has v9 apps, it lists the vault with the service principal in
`default/altinn-appsettings-secret` every poll interval and when a new app is deployed, and then writes every v9 app's
Secret that changed. When it cannot list the
vault, it writes from the last listing of the cluster's credential, so the apps keep their Secrets and a new app gets
one. Without such a listing, as after the credential changed, a new app's pods wait for their Secret.

For an app with a database the operator made, `cnpgsync` writes `postgresql.json` into the same Secret, as it does into
`<org>-<app>-deployment-secrets` for a v8 app. The app reads it as configuration, under `PostgreSQL:ConnectionString`.
`appsecretsync` keeps it when it writes `secrets.json`, since the contract lists it as an optional app secrets file.

A failed listing is a failed run of the controller `appsecretsync_vault`, whose `error.type` says why. The operator
lists the vault again at the next poll interval:

- `credential_missing`: the cluster has no `altinn-appsettings-secret`, which every runtime cluster has.
- `credential_unreadable`: the operator could not read `altinn-appsettings-secret` from its cache.
- `credential_invalid` or `vault_refused`: the service principal is wrong, or may not list and get the vault's
  secrets.
- `vault_unreachable`: the vault did not answer.
- `vault_throttled`: the vault limited the operator's requests.
- `secret_unreadable`: the vault listed a secret but did not give its value.

A failed run of the controller `appsecretsync` is one app's. Its `error.type` is `app_release_deployment_unreadable`
when the operator cannot read the app release deployment on the app's `HelmRelease`, `no_app_secrets_file` when the
app's runtime version has no app secrets file that every app has, or more than one, and `write_secret` when the API server refused the Secret,
such as one over the 1 MiB a Secret holds.

To see which keys an app gets, without their values, replace the placeholders and run the command below. For a long
release name, the Secret's name is cut like the chart's names, and the app's pod template has it.

```sh
kubectl -n default get secret '<org>-<app>-deployment-app-secrets' -o json \
  | jq -r '.data["secrets.json"] | @base64d | fromjson | [paths(scalars) | map(tostring) | join(":")] | .[]'
```
