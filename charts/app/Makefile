.PHONY: lint test start stop test-e2e compare-fleet sync-test-app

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

# Copies the .NET stand-in into a checkout of an app repository in Gitea, such as ttd/kjor-test, which then shows on
# its page what a real environment gives an app on runtime version 9. The app repository keeps its own
# deployment/app.yaml and App/config, which Designer reads when it releases and deploys the app.
# APP: the app repository's checkout.
STAND_IN := test/dotnet-app
sync-test-app:
	@test -d "$(APP)/.git" || (echo "Set APP to a checkout of the app repository" >&2; exit 1)
	mkdir -p "$(APP)/App"
	cp $(STAND_IN)/App/App.csproj $(STAND_IN)/App/appsettings.json $(STAND_IN)/App/*.cs "$(APP)/App/"
	cp $(STAND_IN)/.dockerignore "$(APP)/.dockerignore"
	cp $(STAND_IN)/alpine.Dockerfile "$(APP)/Dockerfile"
	@echo "Copied the stand-in of $$(git rev-parse --short=10 HEAD)$$(git diff --quiet HEAD -- $(STAND_IN) || echo ' with uncommitted changes') to $(APP)"
