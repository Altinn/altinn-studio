.PHONY: lint test start stop test-e2e compare-fleet

# The deployed apps' source, which altinn-fleet keeps up to date. It is private, so only compare-fleet reads it.
APPS ?= ../../../.reference/altinn-apps
# The chart to compare against, such as a folder or the .tgz of the chart that runs today.
BASE ?=

lint:
	helm lint .

# Renders the fixtures through deploy-app.yaml's steps and compares them with test/_snapshots, which it writes
# outside CI. Also runs deploy-app.yaml's own tests.
test:
	cd test && go test -count=1 ./...
	node --test ../../src/App/azure-pipelines/deploy-app.test.mjs

# devenv's cluster for the e2e tests.
start:
	cd test && go run ./cmd/tester start

stop:
	cd test && go run ./cmd/tester stop

# Installs and upgrades apps with the chart through Flux in devenv's cluster, which it starts outside CI.
test-e2e:
	cd test && go run ./cmd/tester test

compare-fleet:
	@test -n "$(BASE)" || (echo "Set BASE to the chart to compare against" >&2; exit 1)
	cd test && go run ./cmd/compare-fleet --apps $(abspath $(APPS))/prod --environment production --base $(abspath $(BASE)) --ignore-chart-label
	cd test && go run ./cmd/compare-fleet --apps $(abspath $(APPS))/tt02 --environment tt02 --base $(abspath $(BASE)) --ignore-chart-label
