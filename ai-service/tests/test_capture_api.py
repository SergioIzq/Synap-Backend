"""captura-por-telegram tareas 1.1 y 1.2: /internal/capture/classify y /internal/capture/transcribe
responden siempre 200 con un `status` tipado y nunca dejan pasar datos que el modelo inventa."""

import base64

import pytest
from fastapi.testclient import TestClient

from app.core.config import settings
from app.llm.factory import get_llm_provider
from app.llm.provider import LlmInvalidCredentialsError, LlmProvider, LlmProviderUnavailableError, LlmRateLimitedError
from main import app

HEADERS = {"X-Internal-Api-Key": settings.internal_api_key}
ELEMENT = "11111111-1111-1111-1111-111111111111"
BODY = {
    "texto": "llamar al fontanero el viernes #casa",
    "elementos": [{"id": ELEMENT, "ruta": "Casa"}],
    "ahora_local": "2026-12-04T10:00",
    "zona_horaria": "Europe/Madrid",
    "groq_api_key": "gsk_x",
}


class CaptureProvider(LlmProvider):
    def __init__(self, result=None, error=None, text=""):
        self.result, self.error, self.text, self.calls = result, error, text, []

    async def generate_answer(self, *args, **kwargs):
        raise NotImplementedError

    async def chat_step(self, *args, **kwargs):
        raise NotImplementedError

    async def list_models(self, api_key):
        raise NotImplementedError

    async def chat_json(self, messages, api_key, model):
        self.calls.append((messages, api_key, model))
        if self.error:
            raise self.error
        return self.result

    async def transcribe(self, audio, filename, api_key):
        self.calls.append((audio, filename, api_key))
        if self.error:
            raise self.error
        return self.text


@pytest.fixture
def use():
    def _use(provider):
        app.dependency_overrides[get_llm_provider] = lambda: provider
        return provider

    yield _use
    app.dependency_overrides.clear()


def test_task_with_element_date_and_tags(use):
    provider = use(CaptureProvider({
        "tipo": "tarea", "titulo": "Llamar al fontanero", "etiquetas": ["#Casa", "casa"],
        "elemento_id": ELEMENT, "fecha_limite": "2026-12-11", "recordatorio": None,
    }))

    body = TestClient(app).post("/internal/capture/classify", json=BODY, headers=HEADERS).json()

    assert body["status"] == "ok"
    assert body["clasificacion"] == {
        "tipo": "tarea", "titulo": "Llamar al fontanero", "etiquetas": ["casa"],
        "elemento_id": ELEMENT, "fecha_limite": "2026-12-11", "recordatorio": None,
    }
    messages, key, model = provider.calls[0]
    assert "Casa" in messages[1]["content"] and "llamar al fontanero" in messages[1]["content"]
    assert (key, model) == ("gsk_x", settings.groq_model)


def test_note_drops_unknown_element_bad_date_and_keeps_reminder(use):
    use(CaptureProvider({
        "tipo": "nota", "titulo": "Idea de colas", "etiquetas": [], "elemento_id": "otro-id",
        "fecha_limite": "2026-12-11", "recordatorio": {"momento_local": "2026-12-05T09:00", "texto": "Revisar la idea"},
    }))

    clasificacion = TestClient(app).post("/internal/capture/classify", json=BODY, headers=HEADERS).json()["clasificacion"]

    assert clasificacion["elemento_id"] is None
    assert clasificacion["fecha_limite"] is None
    assert clasificacion["recordatorio"] == {"momento_local": "2026-12-05T09:00", "texto": "Revisar la idea"}


def test_malformed_reminder_and_date_are_dropped(use):
    use(CaptureProvider({
        "tipo": "tarea", "titulo": "Algo", "fecha_limite": "el viernes",
        "recordatorio": {"momento_local": "mañana", "texto": "x"},
    }))

    clasificacion = TestClient(app).post("/internal/capture/classify", json=BODY, headers=HEADERS).json()["clasificacion"]

    assert clasificacion["fecha_limite"] is None
    assert clasificacion["recordatorio"] is None


@pytest.mark.parametrize("raw", [{"tipo": "otra", "titulo": "x"}, {"tipo": "nota", "titulo": "  "}, {}])
def test_unusable_answer_is_unavailable(use, raw):
    use(CaptureProvider(raw))

    body = TestClient(app).post("/internal/capture/classify", json=BODY, headers=HEADERS).json()

    assert body == {"status": "unavailable", "clasificacion": None}


@pytest.mark.parametrize(
    ("error", "status"),
    [
        (LlmInvalidCredentialsError(), "invalid_key"),
        (LlmRateLimitedError(), "rate_limited"),
        (LlmProviderUnavailableError(), "unavailable"),
    ],
)
def test_classify_failures_are_typed(use, error, status):
    use(CaptureProvider(error=error))

    response = TestClient(app).post("/internal/capture/classify", json=BODY, headers=HEADERS)

    assert response.status_code == 200
    assert response.json()["status"] == status


def test_transcribe_passes_audio_and_key(use):
    provider = use(CaptureProvider(text="apunta que el lunes paso la ITV"))
    audio = b"OggS-fake"

    body = TestClient(app).post(
        "/internal/capture/transcribe",
        json={"audio_base64": base64.b64encode(audio).decode(), "groq_api_key": "gsk_x"},
        headers=HEADERS,
    ).json()

    assert body == {"status": "ok", "texto": "apunta que el lunes paso la ITV"}
    assert provider.calls[0] == (audio, "voz.ogg", "gsk_x")


def test_transcribe_empty_is_ok_with_empty_text(use):
    use(CaptureProvider(text=""))

    body = TestClient(app).post(
        "/internal/capture/transcribe", json={"audio_base64": base64.b64encode(b"x").decode(), "groq_api_key": "k"}, headers=HEADERS
    ).json()

    assert body == {"status": "ok", "texto": ""}


def test_transcribe_provider_failure_and_bad_audio(use):
    use(CaptureProvider(error=LlmProviderUnavailableError()))
    client = TestClient(app)

    failed = client.post(
        "/internal/capture/transcribe", json={"audio_base64": base64.b64encode(b"x").decode(), "groq_api_key": "k"}, headers=HEADERS
    ).json()
    bad = client.post("/internal/capture/transcribe", json={"audio_base64": "%%%", "groq_api_key": "k"}, headers=HEADERS).json()

    assert failed["status"] == "unavailable"
    assert bad["status"] == "unavailable"


def test_requires_internal_key():
    response = TestClient(app).post("/internal/capture/classify", json=BODY)

    assert response.status_code in (401, 422)
