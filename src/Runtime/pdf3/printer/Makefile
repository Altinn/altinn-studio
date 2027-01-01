.PHONY: help fmt lint test check
.DEFAULT_GOAL := help

help: ## Show this help message
	@echo 'Usage: make [target]'
	@echo ''
	@echo 'Available targets:'
	@grep -E '^[a-zA-Z0-9_-]+:.*?## .*$$' $(MAKEFILE_LIST) | awk 'BEGIN {FS = ":.*?## "}; {printf "  %-16s %s\n", $$1, $$2}'

fmt: ## Format Rust code
	@cargo fmt

lint: ## Run Clippy
	@cargo clippy --all-targets --locked -- -D warnings

test: ## Run all tests
	@cargo test --locked

check: fmt lint test ## Run all local checks
	@echo "✓ All checks passed"
