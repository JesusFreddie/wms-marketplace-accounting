# WMS — управленческий учёт складской торговли
# dotnet ищется в PATH, затем в ~/.dotnet/dotnet и стандартных каталогах.
# При необходимости можно переопределить: make run DOTNET=/путь/к/dotnet

DOTNET ?= $(shell if command -v dotnet >/dev/null 2>&1; then command -v dotnet; \
	elif [ -x "$(HOME)/.dotnet/dotnet" ]; then echo "$(HOME)/.dotnet/dotnet"; \
	elif [ -x /usr/share/dotnet/dotnet ]; then echo /usr/share/dotnet/dotnet; \
	elif [ -x /usr/lib/dotnet/dotnet ]; then echo /usr/lib/dotnet/dotnet; \
	else echo dotnet; fi)

# Локально установленный SDK и инструменты (dotnet-ef) из ~/.dotnet
export PATH := $(HOME)/.dotnet/tools:$(HOME)/.dotnet:$(PATH)

CONFIG ?= Debug
MIGRATION ?=

.DEFAULT_GOAL := run

.PHONY: run build test check clean reset-db migrate help

## Запустить приложение (http://localhost:5080)
run:
	$(DOTNET) run

## Собрать решение
build:
	$(DOTNET) build Wms.sln -c $(CONFIG)

## Запустить тесты
test:
	$(DOTNET) test Wms.sln -c $(CONFIG)

## Сборка и тесты
check: build test

## Удалить сгенерированную БД (при следующем запуске пересоздастся и наполнится демо-данными)
reset-db:
	rm -f src/Wms.Web/wms.db src/Wms.Web/wms.db-shm src/Wms.Web/wms.db-wal

## Очистить артефакты сборки
clean:
	$(DOTNET) clean Wms.sln
	rm -rf src/*/bin src/*/obj tests/*/bin tests/*/obj bin obj

## Создать миграцию EF Core: make migrate MIGRATION=AddSomething
migrate:
	@if [ -z "$(MIGRATION)" ]; then \
		echo "Укажите имя миграции: make migrate MIGRATION=AddSomething"; \
		exit 1; \
	fi
	$(DOTNET) ef migrations add $(MIGRATION) \
		--project src/Wms.Infrastructure \
		--startup-project src/Wms.Infrastructure \
		--output-dir Migrations

## Показать список команд
help:
	@echo "Доступные команды:"
	@echo "  make            — запустить приложение (http://localhost:5080)"
	@echo "  make run        — запустить приложение"
	@echo "  make build      — собрать решение ($(CONFIG))"
	@echo "  make test       — запустить тесты"
	@echo "  make check      — сборка + тесты"
	@echo "  make reset-db   — удалить wms.db (демо-данные пересоздадутся при запуске)"
	@echo "  make clean      — очистить артефакты сборки"
	@echo "  make migrate MIGRATION=Имя — создать миграцию EF Core"
	@echo "  make help       — эта справка"
