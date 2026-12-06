.PHONY: lint test start stop test-e2e compare-fleet

lint:
	helm lint .

# Renders the fixtures and compares them with test/_snapshots. Also runs deploy-app.yaml's own tests.
test:
	cd test && go test -count=1 ./...
	node --test ../../src/App/azure-pipelines/deploy-app.test.mjs

start:
	cd test && go run ./cmd/tester start

stop:
	cd test && go run ./cmd/tester stop

# Starts devenv's cluster outside CI.
test-e2e:
	cd test && go run ./cmd/tester test

# The deployed apps' source from altinn-fleet is private, so this runs only locally.
# APPS: a checkout of the deployed apps. BASE: the chart to compare with.
compare-fleet:
	@test -n "$(APPS)" -a -n "$(BASE)" || (echo "Set APPS and BASE" >&2; exit 1)
	cd test && go run ./cmd/compare-fleet --apps $(abspath $(APPS))/prod --environment production --base $(abspath $(BASE)) --ignore-chart-label --ignore-default-strategy
	cd test && go run ./cmd/compare-fleet --apps $(abspath $(APPS))/tt02 --environment tt02 --base $(abspath $(BASE)) --ignore-chart-label --ignore-default-strategy
