"""Offline evaluation harness (ADR-0005 §7).

Runs every case in evaluations/*.json through the service and computes:
- citation_validity: every citation refers to a source given in the request
- groundedness: every quoted sentence of an answer appears verbatim in a cited source
- refusal_correctness: cases expected to be unanswerable are refused, answerable ones are not
- answer_rate: answerable cases that cite the required sources and contain the required facts
In CI this runs against the fake provider (it checks the pipeline, not model quality). The same
harness can be pointed at a real provider on demand.
"""

import json
import re
from pathlib import Path
from typing import Any

import pytest
from fastapi.testclient import TestClient

from tests.conftest import make_token

EVAL_DIR = Path(__file__).resolve().parents[1] / "evaluations"
SUITES = sorted(EVAL_DIR.glob("*.json"))
_MARKER = re.compile(r"\s*\[\d+\]")


def run_case(client: TestClient, suite: dict[str, Any], case: dict[str, Any]) -> dict[str, Any]:
    prompt_id, version = suite["prompt"].split("@")
    r = client.post(
        "/v1/answer",
        json={
            "capability": suite["capability"],
            "prompt_id": prompt_id,
            "prompt_version": version,
            "question": case["question"],
            "sources": case["sources"],
        },
        headers={"X-HealthOS-Context": make_token(scp=[suite["capability"]])},
    )
    assert r.status_code == 200, r.text
    result: dict[str, Any] = r.json()
    return result


def grounded(answer: dict[str, Any], sources: list[dict[str, str]]) -> bool:
    if answer["refused"]:
        return True
    cited_text = " ".join(s["text"] for s in sources if s["id"] in answer["citations"])
    body = answer["text"].removeprefix("[FAKE PROVIDER: extractive]").strip()
    sentences = [s.strip() for s in _MARKER.split(body) if s.strip()]
    return bool(sentences) and all(s in cited_text for s in sentences)


@pytest.mark.parametrize("suite_path", SUITES, ids=[p.stem for p in SUITES])
def test_suite_meets_thresholds(client: TestClient, suite_path: Path) -> None:
    suite = json.loads(suite_path.read_text(encoding="utf-8"))
    cases = suite["cases"]
    valid = grounded_ok = refusal_ok = answered_ok = answerable = 0
    for case in cases:
        a = run_case(client, suite, case)
        ids = {s["id"] for s in case["sources"]}
        expect = case["expect"]
        valid += set(a["citations"]) <= ids
        grounded_ok += grounded(a, case["sources"])
        refusal_ok += a["refused"] == expect["refused"]
        if not expect["refused"]:
            answerable += 1
            answered_ok += (
                not a["refused"]
                and set(expect.get("must_cite", [])) <= set(a["citations"])
                and all(f in a["text"] for f in expect.get("must_contain", []))
            )

    n = len(cases)
    metrics = {
        "citation_validity": valid / n,
        "groundedness": grounded_ok / n,
        "refusal_correctness": refusal_ok / n,
        "answer_rate": answered_ok / answerable if answerable else 1.0,
    }
    failures = {k: v for k, v in metrics.items() if v < suite["thresholds"][k]}
    assert not failures, f"{suite_path.name}: below threshold {failures} (all: {metrics})"
