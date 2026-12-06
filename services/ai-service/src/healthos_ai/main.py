from pathlib import Path
from typing import Annotated, Literal

from fastapi import Depends, FastAPI, HTTPException, status
from pydantic import BaseModel, Field

from healthos_ai import __version__
from healthos_ai.config import Settings, get_settings
from healthos_ai.providers import SourcePassage, build_provider
from healthos_ai.security import RequestContext, require_context


class GenerateRequest(BaseModel):
    capability: str = Field(pattern=r"^ai\.[a-z0-9-]+$")
    prompt_id: str = Field(min_length=1, max_length=200)
    prompt_version: str = Field(min_length=1, max_length=50)
    input_text: str = Field(min_length=1, max_length=20_000)
    max_output_tokens: int = Field(default=512, ge=1, le=4096)


class DraftResponse(BaseModel):
    """AI output is always a draft. Only core-api domain modules, after human approval,
    can turn a draft into a final record."""

    status: Literal["draft"] = "draft"
    capability: str
    prompt_id: str
    prompt_version: str
    provider: str
    model_id: str
    text: str
    input_tokens: int
    output_tokens: int


PROMPTS_DIR = Path(__file__).resolve().parents[2] / "prompts"


def load_prompt(prompt_id: str, version: str) -> str | None:
    """Prompts are versioned files: prompts/<id>/<version>.md (ids and versions are validated patterns)."""
    path = PROMPTS_DIR / prompt_id / f"{version}.md"
    return path.read_text(encoding="utf-8") if path.is_file() else None


class SourceIn(BaseModel):
    id: str = Field(pattern=r"^[A-Za-z0-9:._-]{1,100}$")
    title: str = Field(max_length=200)
    text: str = Field(min_length=1, max_length=4000)


class AnswerRequest(BaseModel):
    capability: str = Field(pattern=r"^ai\.[a-z0-9-]+$")
    prompt_id: str = Field(pattern=r"^[a-z0-9]+(\.[a-z0-9-]+)*$", max_length=100)
    prompt_version: str = Field(pattern=r"^[0-9]{1,4}$")
    question: str = Field(min_length=1, max_length=2000)
    sources: list[SourceIn] = Field(max_length=12)
    max_output_tokens: int = Field(default=512, ge=1, le=4096)


class AnswerResponse(BaseModel):
    """A grounded draft answer. Citations are ids of the sources supplied in the request."""

    status: Literal["draft"] = "draft"
    capability: str
    prompt_id: str
    prompt_version: str
    provider: str
    model_id: str
    text: str
    citations: list[str]
    refused: bool
    input_tokens: int
    output_tokens: int


def create_app() -> FastAPI:
    app = FastAPI(
        title="HealthOS AI Service",
        version=__version__,
        docs_url=None,  # internal service; OpenAPI exposed only at /openapi.json for contract tests
        redoc_url=None,
    )

    @app.get("/health/live")
    def live() -> dict[str, str]:
        return {"status": "ok"}

    @app.get("/health/ready")
    def ready(settings: Annotated[Settings, Depends(get_settings)]) -> dict[str, str]:
        try:
            provider = build_provider(settings.provider)
        except ValueError as exc:
            raise HTTPException(status.HTTP_503_SERVICE_UNAVAILABLE, "provider not configured") from exc
        return {"status": "ok", "provider": provider.name}

    @app.post("/v1/generate", response_model=DraftResponse)
    def generate(
        body: GenerateRequest,
        ctx: Annotated[RequestContext, Depends(require_context)],
        settings: Annotated[Settings, Depends(get_settings)],
    ) -> DraftResponse:
        if body.capability not in ctx.capabilities:
            raise HTTPException(status.HTTP_403_FORBIDDEN, "capability not permitted for this context")
        provider = build_provider(settings.provider)
        result = provider.generate(
            system=f"{body.prompt_id}@{body.prompt_version}",
            prompt=body.input_text,
            max_output_tokens=body.max_output_tokens,
        )
        return DraftResponse(
            capability=body.capability,
            prompt_id=body.prompt_id,
            prompt_version=body.prompt_version,
            provider=provider.name,
            model_id=result.model_id,
            text=result.text,
            input_tokens=result.input_tokens,
            output_tokens=result.output_tokens,
        )

    @app.post("/v1/answer", response_model=AnswerResponse)
    def answer(
        body: AnswerRequest,
        ctx: Annotated[RequestContext, Depends(require_context)],
        settings: Annotated[Settings, Depends(get_settings)],
    ) -> AnswerResponse:
        if body.capability not in ctx.capabilities:
            raise HTTPException(status.HTTP_403_FORBIDDEN, "capability not permitted for this context")
        system = load_prompt(body.prompt_id, body.prompt_version)
        if system is None:
            raise HTTPException(status.HTTP_400_BAD_REQUEST, "unknown prompt version")
        if len({s.id for s in body.sources}) != len(body.sources):
            raise HTTPException(status.HTTP_400_BAD_REQUEST, "duplicate source ids")

        provider = build_provider(settings.provider)
        result = provider.answer(
            system=system,
            question=body.question,
            sources=[SourcePassage(s.id, s.title, s.text) for s in body.sources],
            max_output_tokens=body.max_output_tokens,
        )
        known = {s.id for s in body.sources}
        if not set(result.citations) <= known:
            # Never pass on an answer that cites something it was not given.
            raise HTTPException(status.HTTP_502_BAD_GATEWAY, "model cited unknown sources")
        return AnswerResponse(
            capability=body.capability,
            prompt_id=body.prompt_id,
            prompt_version=body.prompt_version,
            provider=provider.name,
            model_id=result.model_id,
            text=result.text,
            citations=list(result.citations),
            refused=result.refused,
            input_tokens=result.input_tokens,
            output_tokens=result.output_tokens,
        )

    return app


app = create_app()
