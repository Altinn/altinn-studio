.PHONY: help fmt lint test tidy check golangci-lint
.DEFAULT_GOAL := help

# The shared Go code's linter configuration, so the three modules follow the same rules.
GOLANGCI_CONFIG = ../go/.golangci.yml

help: ## Show this help message
	@grep -E '^[a-zA-Z_-]+:.*?## .*$$' $(MAKEFILE_LIST) | awk 'BEGIN {FS = ":.*?## "}; {printf "  %-15s %s\n", $$1, $$2}'

tidy: ## Tidy go modules
	@go mod tidy

fmt: golangci-lint ## Format Go code
	@"$(GOLANGCI_LINT)" fmt --config "$(GOLANGCI_CONFIG)"

lint: golangci-lint ## Run linters
	@"$(GOLANGCI_LINT)" run --config "$(GOLANGCI_CONFIG)" ./...

test: ## Run unit tests
	@go test -race ./...

check: tidy fmt lint test ## Run tidy, fmt, lint, and test

LOCALBIN ?= $(shell pwd)/bin
GOLANGCI_LINT = $(LOCALBIN)/golangci-lint
# renovate: datasource=go depName=github.com/golangci/golangci-lint/v2
GOLANGCI_LINT_VERSION ?= v2.15.0

golangci-lint: $(GOLANGCI_LINT) ## Download golangci-lint locally if necessary.
$(GOLANGCI_LINT):
	@mkdir -p "$(LOCALBIN)"
	GOBIN="$(LOCALBIN)" go install github.com/golangci/golangci-lint/v2/cmd/golangci-lint@$(GOLANGCI_LINT_VERSION)
