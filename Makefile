.PHONY: restore build test live-test verify smoke container deploy-validate

restore:
	dotnet restore WASalesTax.sln

build:
	dotnet build WASalesTax.sln -c Release --no-restore

test:
	dotnet test WASalesTax.Tests/WASalesTax.Tests.csproj -c Release --no-build --filter "Category!=Live"

live-test:
	dotnet test WASalesTax.Tests/WASalesTax.Tests.csproj -c Release --no-build --filter "Category=Live"

verify:
	./scripts/validate.sh

smoke:
	./scripts/smoke-check.sh

container:
	docker compose config
	docker build -t salestax:dev .

deploy-validate:
	docker compose config
