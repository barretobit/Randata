"""PATCH /finance/admin/assets/{symbol}: edit a tracked asset's name and properties."""

import json
from datetime import date
from types import SimpleNamespace

import pytest
from fastapi.testclient import TestClient

from app import catalog
from app.asset_repository import merge_properties, update_asset
from app.main import app
from app.routers.finance import admin_endpoints
from conftest import ADMIN_HEADERS, FakeSession

KOSPI_PATH = "/finance/admin/assets/%5EKS11"


def asset_row(symbol="^KS11", name="KOSPI Composite Index", asset_type="index", properties=None):
    return SimpleNamespace(
        symbol=symbol, name=name, asset_type=asset_type,
        properties=json.dumps(properties or {}), inception_date=date(1996, 12, 11),
    )


class RecordingSession(FakeSession):
    """A FakeSession that also keeps every statement with its parameters."""

    def __init__(self, reads=()):
        super().__init__(reads)
        self.statements = []

    def execute(self, statement, params=None, **options):
        self.statements.append((str(statement), params))
        return super().execute(statement, params, **options)


@pytest.fixture
def client():
    # No `with`: startup (catalog/cache load, scheduler) does not run.
    yield TestClient(app)
    catalog._build_from([])


@pytest.fixture
def recorded_updates(monkeypatch):
    """Replace the database update and the catalogue reload; record what the endpoint asked for."""
    calls = {"updates": [], "catalog_loads": 0}

    def fake_update_asset(symbol, name=None, property_changes=None):
        calls["updates"].append((symbol, name, property_changes))
        if symbol != "^KS11":
            return None
        return {
            "symbol": symbol, "name": name or "KOSPI Composite Index", "asset_type": "index",
            "properties": merge_properties({}, property_changes or {}), "inception_date": None,
        }

    def fake_catalog_load():
        calls["catalog_loads"] += 1
        return True

    monkeypatch.setattr(admin_endpoints, "update_asset", fake_update_asset)
    monkeypatch.setattr(admin_endpoints.catalog, "load", fake_catalog_load)
    return calls


# ----- merge_properties -----

def test_merge_properties_sets_replaces_and_keeps_other_keys():
    current = {"display": "XAU", "unit": "USD per troy ounce"}
    assert merge_properties(current, {"display": "GOLD", "region": "GLO"}) == {
        "display": "GOLD", "unit": "USD per troy ounce", "region": "GLO",
    }


def test_merge_properties_removes_keys_set_to_none():
    assert merge_properties({"display": "XAU", "unit": "oz"}, {"unit": None, "missing": None}) == {"display": "XAU"}


def test_merge_properties_leaves_the_current_properties_unchanged():
    current = {"region": "US"}
    merge_properties(current, {"region": "KR"})
    assert current == {"region": "US"}


# ----- update_asset -----

def test_update_asset_merges_properties_and_keeps_the_name_when_none_is_given():
    session = RecordingSession(reads=[[asset_row(properties={"display": "KOSPI"})]])
    asset = update_asset("^KS11", property_changes={"region": "KR"}, session=session)

    assert asset["name"] == "KOSPI Composite Index"
    assert asset["properties"] == {"display": "KOSPI", "region": "KR"}
    update_statement, update_params = session.statements[-1]
    assert update_statement.startswith("UPDATE assets SET name = :name, properties = :properties")
    assert update_params == {
        "symbol": "^KS11", "name": "KOSPI Composite Index",
        "properties": json.dumps({"display": "KOSPI", "region": "KR"}),
    }
    assert session.commits == 1


def test_update_asset_renames_without_touching_the_properties():
    session = RecordingSession(reads=[[asset_row(symbol="AMD", name="AMD", asset_type="stock")]])
    asset = update_asset("AMD", name="Advanced Micro Devices", session=session)

    assert asset["name"] == "Advanced Micro Devices"
    assert asset["properties"] == {}
    assert session.statements[-1][1]["name"] == "Advanced Micro Devices"


def test_update_asset_returns_none_and_writes_nothing_for_an_unknown_symbol():
    session = RecordingSession(reads=[[]])
    assert update_asset("NOPE", name="Nope", session=session) is None
    assert len(session.statements) == 1
    assert session.commits == 0


# ----- the endpoint -----

def test_patch_requires_the_admin_key(client, recorded_updates):
    assert client.patch(KOSPI_PATH, json={"properties": {"region": "KR"}}).status_code == 403
    assert recorded_updates["updates"] == []


def test_patch_updates_the_asset_and_reloads_the_catalogue(client, recorded_updates):
    response = client.patch(KOSPI_PATH, json={"properties": {"region": "KR"}}, headers=ADMIN_HEADERS)

    assert response.status_code == 200
    assert response.json()["properties"] == {"region": "KR"}
    assert recorded_updates["updates"] == [("^KS11", None, {"region": "KR"})]
    assert recorded_updates["catalog_loads"] == 1


def test_patch_trims_the_new_name(client, recorded_updates):
    response = client.patch(KOSPI_PATH, json={"name": "  KOSPI  "}, headers=ADMIN_HEADERS)

    assert response.status_code == 200
    assert recorded_updates["updates"] == [("^KS11", "KOSPI", {})]


def test_patch_answers_404_for_an_untracked_symbol(client, recorded_updates):
    response = client.patch("/finance/admin/assets/NOPE", json={"name": "Nope"}, headers=ADMIN_HEADERS)

    assert response.status_code == 404
    assert recorded_updates["catalog_loads"] == 0


@pytest.mark.parametrize("body", [
    {},
    {"properties": {}},
    {"name": "   "},
    {"properties": {"name": "KOSPI"}},
    {"properties": {"symbol": "^KOSPI", "region": "KR"}},
    {"name": "x" * 101},
])
def test_patch_rejects_bodies_that_change_nothing_or_clash(client, recorded_updates, body):
    response = client.patch(KOSPI_PATH, json=body, headers=ADMIN_HEADERS)

    assert response.status_code == 422
    assert recorded_updates["updates"] == []


def test_patched_region_is_served_by_the_public_catalogue(client, fake_session):
    fake_session.reads = [
        [asset_row()],                                # update_asset reads the stored row
        [],                                           # the UPDATE itself
        [asset_row(properties={"region": "KR"})],     # catalog.load() reads every asset
    ]
    response = client.patch(KOSPI_PATH, json={"properties": {"region": "KR"}}, headers=ADMIN_HEADERS)
    assert response.status_code == 200

    indexes = client.get("/finance/assets").json()["indexes"]
    assert indexes == [{"symbol": "^KS11", "name": "KOSPI Composite Index", "region": "KR"}]
