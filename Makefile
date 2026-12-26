# Run from the repository root. Individual targets can be used on each host.
CMAKE ?= cmake
DOTNET ?= dotnet
BUILD_TYPE ?= Debug
SERVER_BUILD_DIR ?= build/server

.PHONY: all server client test test-server test-client test-client-core test-integration
all: server client

server:
	$(CMAKE) -S server -B $(SERVER_BUILD_DIR) -DCMAKE_BUILD_TYPE=$(BUILD_TYPE)
	$(CMAKE) --build $(SERVER_BUILD_DIR) --config $(BUILD_TYPE)

client:
	cd client && $(DOTNET) build SpaceInvadersClient.sln --configuration $(BUILD_TYPE) -p:EnableWindowsTargeting=true

test: test-server test-client test-integration

test-server: server
	ctest --test-dir $(SERVER_BUILD_DIR) -C $(BUILD_TYPE) --output-on-failure

test-client:
	cd client && $(DOTNET) run --project TestRunner/SpaceInvadersClient.Tests.csproj --configuration $(BUILD_TYPE)

test-client-core:
	cd client && $(DOTNET) run --project TestRunner/SpaceInvadersClient.Tests.csproj --configuration $(BUILD_TYPE) -- --no-network

test-integration: server
	cd client && $(DOTNET) run --project TestRunner/SpaceInvadersClient.Tests.csproj --configuration $(BUILD_TYPE) -- --integration-only --server "$(abspath $(SERVER_BUILD_DIR)/space-server)"
