from typing import Any

from fastapi.testclient import TestClient

from healthos_ai.providers import REFUSAL
from tests.conftest import make_token

SOURCES = [
    {
        "id": "c1",
        "title": "Synthetic cleaning SOP",
        "text": "Wipe the device with 70% alcohol. Let it dry for two minutes.",
    },
    {"id": "c2", "title": "Synthetic storage SOP", "text": "Store reagents between 2 and 8 degrees Celsius."},
]


def body(question: str, sources: list[dict[str, str]] | None = None, **kw: Any) -> dict[str, Any]:
    return {
        "capability": "ai.knowledge-copilot",
        "prompt_id": "knowledge.answer",
        "prompt_version": "1",
        "question": question,
        "sources": SOURCES if sources is None else sources,
        **kw,
    }


def ask(client: TestClient, payload: dict[str, Any], scp: list[str] | None = None) -> Any:
    token = make_token(scp=scp or ["ai.knowledge-copilot"])
    return client.post("/v1/answer", json=payload, headers={"X-HealthOS-Context": token})


def test_answer_is_a_cited_draft(client: TestClient) -> None:
    r = ask(client, body("How long should the device dry after cleaning?"))
    assert r.status_code == 200
    data = r.json()
    assert data["status"] == "draft"
    assert data["citations"] == ["c1"]
    assert "two minutes" in data["text"]
    assert data["refused"] is False


def test_refuses_without_relevant_sources(client: TestClient) -> None:
    data = ask(client, body("What is the parking policy?")).json()
    assert data["refused"] is True
    assert data["citations"] == []
    assert data["text"] == REFUSAL


def test_refuses_with_no_sources(client: TestClient) -> None:
    data = ask(client, body("How long should the device dry?", sources=[])).json()
    assert data["refused"] is True


def test_requires_the_capability(client: TestClient) -> None:
    assert ask(client, body("drying time"), scp=["ai.sop-copilot"]).status_code == 403


def test_unknown_prompt_version_rejected(client: TestClient) -> None:
    assert ask(client, body("drying time", prompt_version="99")).status_code == 400


def test_prompt_id_cannot_traverse_paths(client: TestClient) -> None:
    assert ask(client, body("drying time", prompt_id="../secrets")).status_code == 422


def test_duplicate_source_ids_rejected(client: TestClient) -> None:
    assert ask(client, body("drying time", sources=[SOURCES[0], SOURCES[0]])).status_code == 400


def test_requires_context(client: TestClient) -> None:
    assert client.post("/v1/answer", json=body("drying time")).status_code == 401
