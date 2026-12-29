.DEFAULT_GOAL := no-default

no-default:
	$(error You must specify a make target)

migrate-data:
ifndef name
	$(error name is required. Usage: make migrate-data name=YourMigrationName)
endif
	dotnet ef migrations add $(name) --context DataContext --project backend/Cleanuparr.Persistence.Sqlite/Cleanuparr.Persistence.Sqlite.csproj --startup-project backend/Cleanuparr.Api/Cleanuparr.Api.csproj --output-dir Migrations/Data

migrate-events:
ifndef name
	$(error name is required. Usage: make migrate-events name=YourMigrationName)
endif
	dotnet ef migrations add $(name) --context EventsContext --project backend/Cleanuparr.Persistence.Sqlite/Cleanuparr.Persistence.Sqlite.csproj --startup-project backend/Cleanuparr.Api/Cleanuparr.Api.csproj --output-dir Migrations/Events

migrate-users:
ifndef name
	$(error name is required. Usage: make migrate-users name=YourMigrationName)
endif
	dotnet ef migrations add $(name) --context UsersContext --project backend/Cleanuparr.Persistence.Sqlite/Cleanuparr.Persistence.Sqlite.csproj --startup-project backend/Cleanuparr.Api/Cleanuparr.Api.csproj --output-dir Migrations/Users

PG_DUMMY = DATABASE_PROVIDER=postgres POSTGRES_HOST=localhost POSTGRES_PORT=5432 POSTGRES_USER=postgres POSTGRES_PASS=postgres POSTGRES_DB=cleanuparr

migrate-postgres-data:
ifndef name
	$(error name is required. Usage: make migrate-postgres-data name=YourMigrationName)
endif
	$(PG_DUMMY) dotnet ef migrations add $(name) --context DataContext --project backend/Cleanuparr.Persistence.Postgres/Cleanuparr.Persistence.Postgres.csproj --startup-project backend/Cleanuparr.Api/Cleanuparr.Api.csproj --output-dir Migrations/Data

migrate-postgres-events:
ifndef name
	$(error name is required. Usage: make migrate-postgres-events name=YourMigrationName)
endif
	$(PG_DUMMY) dotnet ef migrations add $(name) --context EventsContext --project backend/Cleanuparr.Persistence.Postgres/Cleanuparr.Persistence.Postgres.csproj --startup-project backend/Cleanuparr.Api/Cleanuparr.Api.csproj --output-dir Migrations/Events

migrate-postgres-users:
ifndef name
	$(error name is required. Usage: make migrate-postgres-users name=YourMigrationName)
endif
	$(PG_DUMMY) dotnet ef migrations add $(name) --context UsersContext --project backend/Cleanuparr.Persistence.Postgres/Cleanuparr.Persistence.Postgres.csproj --startup-project backend/Cleanuparr.Api/Cleanuparr.Api.csproj --output-dir Migrations/Users

release-check:
	@previous=$$(gh release view --json tagName --jq .tagName) || exit 1; \
	published=$$(gh release view --json publishedAt --jq .publishedAt); \
	echo "Previous release: $$previous ($$published)"; \
	echo ""; \
	if ! breaking=$$(gh api --paginate "repos/{owner}/{repo}/issues?labels=breaking&state=closed&since=$$published&per_page=100" \
		--jq ".[] | select(.pull_request.merged_at > \"$$published\") | \"  #\(.number) \(.title)\""); then \
		echo "Failed to query pull request labels:" >&2; \
		echo "$$breaking" >&2; \
		exit 1; \
	fi; \
	if [ -n "$$breaking" ]; then \
		echo "Breaking changes merged since $$previous:"; \
		echo "$$breaking"; \
		echo ""; \
		echo "=> the next release must bump the MINOR"; \
	else \
		echo "No breaking changes merged since $$previous"; \
		echo ""; \
		echo "=> the next release can be a PATCH"; \
	fi

release-notes:
ifndef version
	$(error version is required. Usage: make release-notes version=2.11.0)
endif
	@previous=$$(gh release view --json tagName --jq .tagName); \
	gh api -X POST repos/{owner}/{repo}/releases/generate-notes \
		-f tag_name=v$(version) -f target_commitish=main -f previous_tag_name=$$previous --jq .body

docker-build:
ifndef tag
	$(error tag is required. Usage: make docker-build tag=latest version=1.0.0)
endif
ifndef version
	$(error version is required. Usage: make docker-build tag=latest version=1.0.0)
endif
	DOCKER_BUILDKIT=1 docker build \
		--build-arg VERSION=$(version) \
		-t cleanuparr:$(tag) \
		.

STRESS_PROJECT_NAME ?= cleanuparr-stress
STRESS_WORKTREE ?= /tmp/$(STRESS_PROJECT_NAME)-wt
STRESS_APP_REF ?= HEAD
STRESS_APP_IMAGE ?= $(STRESS_PROJECT_NAME)-app
STRESS_MOCK_IMAGE ?= $(STRESS_PROJECT_NAME)-mock
STRESS_APP_PORT ?= 5000
STRESS_MOCK_PORT ?= 9100
STRESS_MEM_LIMIT ?= 512m
STRESS_CPU_LIMIT ?= 1.0
STRESS_DB ?= sqlite
STRESS_CLIENT ?= qbittorrent
STRESS_LIBRARY ?=
ifeq ($(STRESS_LIBRARY),small)
STRESS_LIBRARY_TORRENTS ?= 100
STRESS_LIBRARY_MOVIES ?= 500
STRESS_LIBRARY_TOTAL_EPISODES ?= 2500
STRESS_LIBRARY_QUEUE ?= 10
STRESS_LIBRARY_FILES ?= 10
else ifeq ($(STRESS_LIBRARY),medium)
STRESS_LIBRARY_TORRENTS ?= 1000
STRESS_LIBRARY_MOVIES ?= 2000
STRESS_LIBRARY_TOTAL_EPISODES ?= 20000
STRESS_LIBRARY_QUEUE ?= 50
STRESS_LIBRARY_FILES ?= 10
else ifeq ($(STRESS_LIBRARY),large)
STRESS_LIBRARY_TORRENTS ?= 10000
STRESS_LIBRARY_MOVIES ?= 10000
STRESS_LIBRARY_TOTAL_EPISODES ?= 100000
STRESS_LIBRARY_QUEUE ?= 500
STRESS_LIBRARY_FILES ?= 10
else ifneq ($(STRESS_LIBRARY),)
$(error unknown STRESS_LIBRARY '$(STRESS_LIBRARY)'. Expected small, medium or large.)
endif
STRESS_ITEMS_EPISODES ?= $(if $(STRESS_EPISODES_PER_SERIES),$(STRESS_EPISODES_PER_SERIES),20)
STRESS_ITEMS_SERIES ?= $(if $(STRESS_SERIES),$(STRESS_SERIES),$(if $(STRESS_LIBRARY_TOTAL_EPISODES),$(shell expr $(STRESS_LIBRARY_TOTAL_EPISODES) / $(STRESS_ITEMS_EPISODES)),1000))
STRESS_ITEMS_MOVIES ?= $(if $(STRESS_MOVIES),$(STRESS_MOVIES),$(if $(STRESS_LIBRARY_MOVIES),$(STRESS_LIBRARY_MOVIES),1000))
STRESS_ITEMS_QUEUE ?= $(if $(STRESS_LIBRARY_QUEUE),$(STRESS_LIBRARY_QUEUE),100)
STRESS_ITEMS_TORRENTS ?= $(if $(STRESS_LIBRARY_TORRENTS),$(STRESS_LIBRARY_TORRENTS),100)
STRESS_ITEMS_TORRENT_FILES ?= $(if $(STRESS_LIBRARY_FILES),$(STRESS_LIBRARY_FILES),4)
STRESS_BLOCKED_FILE_SHARE ?= 0.25
STRESS_SEED ?= 42
STRESS_SEED_PRESET ?= $(if $(STRESS_LIBRARY),$(STRESS_LIBRARY),small)
STRESS_SEED_ARGS ?= --preset $(STRESS_SEED_PRESET)
STRESS_PUID ?= 1000
STRESS_PGID ?= 1000
STRESS_POSTGRES_USER ?= cleanuparr
STRESS_POSTGRES_PASS ?= cleanuparr
STRESS_POSTGRES_DB ?= cleanuparr
STRESS_POSTGRES_PORT ?= 55432
STRESS_TARGET ?= container
STRESS_APP_BINARY ?=
STRESS_APP_BINARY_ABS = $(if $(STRESS_APP_BINARY),$(abspath $(STRESS_APP_BINARY)),)
STRESS_SCENARIO ?= cfsync-sonarr
STRESS_REPEAT ?= 1
STRESS_PAGE_REQUESTS ?= 50
STRESS_PAGE_CONCURRENCY ?= 4
STRESS_EVENT_RETENTION_DAYS ?= 7
STRESS_ARR_INSTANCES ?= 1
STRESS_CLIENT_INSTANCES ?= 1
STRESS_BLOCKLIST_PATTERNS ?= 5000
STRESS_DISK_ENTRIES ?=
STRESS_LOG_LEVEL ?= Information
STRESS_IDLE_SECONDS ?= 120
STRESS_LONG_RUN_MINUTES ?= 60
STRESS_FEATURES ?=
STRESS_MUTATE_MOCK ?=
STRESS_MUTATE_USER_SET := $(if $(filter command line environment,$(origin STRESS_MUTATE_MOCK)),1,)
STRESS_MUTATE_EFFECTIVE = $(if $(STRESS_MUTATE_USER_SET),$(STRESS_MUTATE_MOCK),$(if $(filter long-run,$(STRESS_SCENARIO)),1,))
STRESS_ALL_SCENARIOS ?= seeker-sonarr seeker-radarr cfsync-sonarr cfsync-radarr queue-cleaner malware-blocker download-cleaner api-pages event-cleanup startup idle
STRESS_OUTPUT_ROOT ?= $(CURDIR)/stress-reports/$(STRESS_PROJECT_NAME)
STRESS_OUTPUT ?= $(STRESS_OUTPUT_ROOT)/$(STRESS_SCENARIO)
STRESS_ALL_ROOT = $(abspath $(if $(filter file,$(origin STRESS_OUTPUT)),$(STRESS_OUTPUT_ROOT),$(STRESS_OUTPUT)))

STRESS_COMPOSE_PROFILES = $(if $(filter postgres,$(STRESS_DB)),--profile postgres)

export STRESS_PROJECT_NAME STRESS_APP_REF STRESS_APP_IMAGE STRESS_MOCK_IMAGE STRESS_APP_PORT STRESS_MOCK_PORT STRESS_CLIENT STRESS_LIBRARY
export STRESS_TARGET STRESS_APP_BINARY
export STRESS_MEM_LIMIT STRESS_CPU_LIMIT STRESS_DB
export STRESS_ITEMS_SERIES STRESS_ITEMS_MOVIES STRESS_ITEMS_EPISODES STRESS_ITEMS_QUEUE
export STRESS_ITEMS_TORRENTS STRESS_ITEMS_TORRENT_FILES STRESS_BLOCKED_FILE_SHARE
export STRESS_PAGE_REQUESTS STRESS_PAGE_CONCURRENCY STRESS_EVENT_RETENTION_DAYS
export STRESS_SEED STRESS_SEED_PRESET STRESS_PUID STRESS_PGID
export STRESS_ARR_INSTANCES STRESS_CLIENT_INSTANCES STRESS_BLOCKLIST_PATTERNS STRESS_DISK_ENTRIES
export STRESS_LOG_LEVEL STRESS_IDLE_SECONDS STRESS_LONG_RUN_MINUTES STRESS_FEATURES
export STRESS_POSTGRES_USER STRESS_POSTGRES_PASS STRESS_POSTGRES_DB STRESS_POSTGRES_PORT

.PHONY: stress-build-mock stress-build-app stress-seed stress-up stress-run stress-down stress stress-all stress-process

stress-build-mock:
	docker build -f Dockerfile.stress-mock -t $(STRESS_MOCK_IMAGE) .

stress-build-app:
	rm -rf $(STRESS_WORKTREE)
	git worktree prune
	git worktree add --detach $(STRESS_WORKTREE) $(STRESS_APP_REF)
	git -C $(STRESS_WORKTREE) apply --check $(CURDIR)/backend/Cleanuparr.StressTests/stress-fast.patch
	git -C $(STRESS_WORKTREE) apply $(CURDIR)/backend/Cleanuparr.StressTests/stress-fast.patch
	sha=$$(git rev-parse $(STRESS_APP_REF)); \
	docker build -f $(STRESS_WORKTREE)/code/Dockerfile \
		--label org.opencontainers.image.revision=$$sha \
		-t $(STRESS_APP_IMAGE) $(STRESS_WORKTREE)/code

stress-seed:
	docker compose -f docker-compose.stress.yml $(STRESS_COMPOSE_PROFILES) --profile seed run --rm --user 0 --entrypoint sh seeder -c 'dotnet Cleanuparr.StressTests.dll --mode seed $(STRESS_SEED_ARGS) && chown -R $$PUID:$$PGID /config'

stress-up:
	STRESS_MUTATE_MOCK='$(STRESS_MUTATE_EFFECTIVE)' docker compose -f docker-compose.stress.yml $(STRESS_COMPOSE_PROFILES) up -d --remove-orphans

stress-run:
	cd backend && STRESS_MUTATE_MOCK='$(STRESS_MUTATE_EFFECTIVE)' dotnet run -c Release --project Cleanuparr.StressTests -- \
		--mode driver --scenario $(STRESS_SCENARIO) --target $(STRESS_TARGET) \
		--items $(if $(filter %-radarr,$(STRESS_SCENARIO)),$(STRESS_ITEMS_MOVIES),$(STRESS_ITEMS_SERIES)) --episodes-per-series $(STRESS_ITEMS_EPISODES) \
		--queue-items $(STRESS_ITEMS_QUEUE) --client $(STRESS_CLIENT) --seed $(STRESS_SEED) \
		--repeat $(STRESS_REPEAT) --output $(abspath $(STRESS_OUTPUT)) $(if $(STRESS_FEATURES),--features $(STRESS_FEATURES),) \
		--app-url http://localhost:$(STRESS_APP_PORT) \
		--mock-admin-url http://localhost:$(STRESS_MOCK_PORT) \
		--db $(STRESS_DB) --postgres-host 127.0.0.1 --postgres-port $(STRESS_POSTGRES_PORT) \
		--postgres-user $(STRESS_POSTGRES_USER) --postgres-password $(STRESS_POSTGRES_PASS) \
		--postgres-database $(STRESS_POSTGRES_DB)

stress-down:
	docker compose -f docker-compose.stress.yml $(STRESS_COMPOSE_PROFILES) --profile seed down -v
	-git worktree remove --force $(STRESS_WORKTREE)

stress:
	@cleanup() { status=$$?; $(MAKE) --no-print-directory stress-down || { [ $$status -ne 0 ] || status=1; }; exit $$status; }; \
	trap cleanup EXIT; \
	set -e; \
	$(MAKE) --no-print-directory stress-build-mock; \
	$(MAKE) --no-print-directory stress-build-app; \
	$(MAKE) --no-print-directory stress-seed; \
	$(MAKE) --no-print-directory stress-up; \
	$(MAKE) --no-print-directory stress-run

stress-process:
	@if [ -z '$(STRESS_APP_BINARY_ABS)' ]; then echo 'STRESS_APP_BINARY is required for stress-process' >&2; exit 2; fi; \
	if [ ! -f '$(STRESS_APP_BINARY_ABS)' ]; then echo "STRESS_APP_BINARY not found: $(STRESS_APP_BINARY_ABS)" >&2; exit 2; fi; \
	set -e; \
	root=$$(mktemp -d "$${TMPDIR:-/tmp}/cleanuparr-stress-process.XXXXXX"); \
	trap 'rm -rf "$$root"' EXIT; \
	config="$$root/config"; \
	(cd backend && env DATABASE_PROVIDER=$(STRESS_DB) STRESS_DB=$(STRESS_DB) \
		POSTGRES_HOST=127.0.0.1 POSTGRES_PORT=$(STRESS_POSTGRES_PORT) \
		POSTGRES_USER=$(STRESS_POSTGRES_USER) POSTGRES_PASS=$(STRESS_POSTGRES_PASS) \
		POSTGRES_DB=$(STRESS_POSTGRES_DB) \
		dotnet run -c Release --project Cleanuparr.StressTests -- \
			--mode seed $(STRESS_SEED_ARGS) --config "$$config" --db $(STRESS_DB)); \
	(cd backend && env STRESS_TARGET=process STRESS_APP_BINARY='$(STRESS_APP_BINARY_ABS)' STRESS_CONFIG_DIR="$$config" STRESS_MUTATE_MOCK='$(STRESS_MUTATE_EFFECTIVE)' \
		dotnet run -c Release --project Cleanuparr.StressTests -- \
			--mode driver --scenario $(STRESS_SCENARIO) --target process --config-dir "$$config" \
			--items $(if $(filter %-radarr,$(STRESS_SCENARIO)),$(STRESS_ITEMS_MOVIES),$(STRESS_ITEMS_SERIES)) --episodes-per-series $(STRESS_ITEMS_EPISODES) \
			--queue-items $(STRESS_ITEMS_QUEUE) --client $(STRESS_CLIENT) --seed $(STRESS_SEED) \
			--repeat $(STRESS_REPEAT) --output $(abspath $(STRESS_OUTPUT)) $(if $(STRESS_FEATURES),--features $(STRESS_FEATURES),) \
			--app-url http://localhost:$(STRESS_APP_PORT) \
			--mock-admin-url http://localhost:$(STRESS_MOCK_PORT) \
			--db $(STRESS_DB) --postgres-host 127.0.0.1 --postgres-port $(STRESS_POSTGRES_PORT) \
			--postgres-user $(STRESS_POSTGRES_USER) --postgres-password $(STRESS_POSTGRES_PASS) \
			--postgres-database $(STRESS_POSTGRES_DB))

stress-all: stress-build-mock stress-build-app
	@all_root='$(STRESS_ALL_ROOT)'; \
	failed=0; \
	user_mutate_set='$(STRESS_MUTATE_USER_SET)'; \
	user_mutate='$(STRESS_MUTATE_MOCK)'; \
	for scenario in $(STRESS_ALL_SCENARIOS); do rm -rf "$$all_root/$$scenario"; done; \
	for scenario in $(STRESS_ALL_SCENARIOS); do \
		if [ "$$user_mutate_set" = 1 ]; then \
			scenario_mutate="$$user_mutate"; \
		elif [ "$$scenario" = long-run ]; then \
			scenario_mutate=1; \
		else \
			scenario_mutate=; \
		fi; \
		echo "=== stress-all: $$scenario"; \
		$(MAKE) --no-print-directory stress-down STRESS_SCENARIO=$$scenario >/dev/null 2>&1 || true; \
		ready=1; \
		if ! $(MAKE) --no-print-directory stress-seed STRESS_SCENARIO=$$scenario STRESS_OUTPUT="$$all_root/$$scenario"; then failed=1; ready=0; fi; \
		if [ $$ready -eq 1 ]; then \
			if ! $(MAKE) --no-print-directory stress-up STRESS_SCENARIO=$$scenario STRESS_OUTPUT="$$all_root/$$scenario" STRESS_MUTATE_MOCK="$$scenario_mutate"; then failed=1; ready=0; fi; \
		fi; \
		if [ $$ready -eq 1 ]; then \
			if ! $(MAKE) --no-print-directory stress-run STRESS_SCENARIO=$$scenario STRESS_OUTPUT="$$all_root/$$scenario" STRESS_MUTATE_MOCK="$$scenario_mutate"; then failed=1; fi; \
		fi; \
		$(MAKE) --no-print-directory stress-down STRESS_SCENARIO=$$scenario >/dev/null 2>&1 || true; \
	done; \
	summary_status=0; \
	(cd backend && dotnet run -c Release --project Cleanuparr.StressTests -- --mode summary --root "$$all_root" $(STRESS_ALL_SCENARIOS)) || summary_status=$$?; \
	if [ $$failed -ne 0 ] || [ $$summary_status -ne 0 ]; then exit 1; fi
