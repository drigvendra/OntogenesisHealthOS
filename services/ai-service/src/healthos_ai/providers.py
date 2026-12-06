"""Model provider abstraction.

Only a deterministic fake provider exists so far, so tests and local development are reproducible,
free, and never send data anywhere. Its output is clearly labelled as fake. Real providers are added
behind the allow-list policy in docs/adrs/0005-ai-architecture.md.
"""

import hashlib
import re
from dataclasses import dataclass
from typing import Protocol

REFUSAL = "I could not find an answer in the approved sources available to you."
_WORD = re.compile(r"[a-z0-9]+")
_SENTENCE = re.compile(r"(?<=[.!?])\s+|\n+")
_STOPWORDS = frozenset(
    "a an and are as at be by can do does for from how i in is it of on or should the this to was what when "
    "where which who why will with you your".split()
)


@dataclass(frozen=True)
class Generation:
    text: str
    model_id: str
    input_tokens: int
    output_tokens: int


@dataclass(frozen=True)
class SourcePassage:
    id: str
    title: str
    text: str


@dataclass(frozen=True)
class Answer:
    text: str
    citations: tuple[str, ...]
    refused: bool
    model_id: str
    input_tokens: int
    output_tokens: int


class ModelProvider(Protocol):
    name: str

    def generate(self, *, system: str, prompt: str, max_output_tokens: int) -> Generation: ...

    def answer(
        self, *, system: str, question: str, sources: list[SourcePassage], max_output_tokens: int
    ) -> Answer: ...


def _terms(text: str) -> set[str]:
    return {w for w in _WORD.findall(text.lower()) if w not in _STOPWORDS and len(w) > 2}


class FakeProvider:
    """Deterministic provider for dev/CI. Same input -> same output.

    `answer` is extractive: it quotes the source sentences that share the most terms with the question
    and cites them, or refuses when nothing matches. It never invents text, so groundedness and citation
    checks can run in CI. It is a pipeline test double, not a quality benchmark.
    """

    name = "fake"
    model_id = "fake-deterministic-1"

    def generate(self, *, system: str, prompt: str, max_output_tokens: int) -> Generation:
        digest = hashlib.sha256(f"{system}\x00{prompt}".encode()).hexdigest()[:12]
        text = f"[FAKE PROVIDER OUTPUT {digest}] This is placeholder text for testing only."
        words = text.split()[:max_output_tokens]
        return Generation(
            text=" ".join(words),
            model_id=self.model_id,
            input_tokens=len((system + " " + prompt).split()),
            output_tokens=len(words),
        )

    def answer(
        self, *, system: str, question: str, sources: list[SourcePassage], max_output_tokens: int
    ) -> Answer:
        wanted = _terms(question)
        scored: list[tuple[int, int, int, str]] = []
        for si, source in enumerate(sources):
            for ki, sentence in enumerate(s.strip() for s in _SENTENCE.split(source.text)):
                overlap = len(wanted & _terms(sentence))
                if sentence and overlap > 0:
                    scored.append((-overlap, si, ki, sentence))
        input_tokens = len(system.split()) + len(question.split()) + sum(len(s.text.split()) for s in sources)
        if not scored:
            return Answer(REFUSAL, (), True, self.model_id, input_tokens, len(REFUSAL.split()))

        best = sorted(scored)[:2]
        cited: list[str] = []
        parts: list[str] = []
        for _, si, _, sentence in sorted(best, key=lambda b: (b[1], b[2])):
            source_id = sources[si].id
            if source_id not in cited:
                cited.append(source_id)
            parts.append(f"{sentence} [{cited.index(source_id) + 1}]")
        words = ("[FAKE PROVIDER: extractive] " + " ".join(parts)).split()[:max_output_tokens]
        return Answer(" ".join(words), tuple(cited), False, self.model_id, input_tokens, len(words))


def build_provider(name: str) -> ModelProvider:
    if name == "fake":
        return FakeProvider()
    raise ValueError(f"unknown or unapproved provider: {name}")
