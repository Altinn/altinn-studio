.PHONY: lint test update-snapshots compare-fleet

# The deployed apps' source, which altinn-fleet keeps up to date. It is private, so only compare-fleet reads it.
APPS ?= ../../../.reference/altinn-apps
# The chart to compare against, such as a folder or the .tgz of the chart that runs today.
BASE ?=

lint:
	helm lint .

test:
	node --test test/render.test.mjs test/chart.test.mjs ../../src/App/azure-pipelines/deploy-app.test.mjs

update-snapshots:
	UPDATE_SNAPSHOTS=1 node --test test/chart.test.mjs

compare-fleet:
	@test -n "$(BASE)" || (echo "Set BASE to the chart to compare against" >&2; exit 1)
	node test/compare-fleet.mjs --apps $(APPS)/prod --environment production --base $(BASE) --ignore-chart-label
	node test/compare-fleet.mjs --apps $(APPS)/tt02 --environment tt02 --base $(BASE) --ignore-chart-label
