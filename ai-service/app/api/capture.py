"""Clasificación y transcripción de capturas desde Telegram (captura-por-telegram design.md D1 y D5).

Como /internal/llm/step, siempre responde 200 con un `status` tipado: la API .NET decide qué
hacer con cada fallo (guardar la nota sin clasificar o pedir que se repita el audio).
"""

import base64
import binascii
import re
from datetime import date, datetime
from typing import Any, Literal

from fastapi import APIRouter, Depends
from pydantic import BaseModel, Field

from app.core.config import settings
from app.core.security import verify_internal_api_key
from app.llm.factory import get_llm_provider
from app.llm.provider import LlmInvalidCredentialsError, LlmProvider, LlmProviderUnavailableError, LlmRateLimitedError

router = APIRouter(prefix="/internal/capture", dependencies=[Depends(verify_internal_api_key)])

MAX_ELEMENTS = 200
MAX_TAGS = 10

Status = Literal["ok", "invalid_key", "rate_limited", "unavailable"]


class CaptureElement(BaseModel):
    id: str
    ruta: str


class ClassifyRequest(BaseModel):
    texto: str = Field(min_length=1)
    elementos: list[CaptureElement] = []
    # Fecha y hora actuales en la zona horaria del usuario, para resolver «mañana», «el viernes»…
    ahora_local: str
    zona_horaria: str
    groq_api_key: str
    groq_model: str | None = None


class Recordatorio(BaseModel):
    momento_local: str
    texto: str


class Clasificacion(BaseModel):
    tipo: Literal["tarea", "nota"]
    titulo: str
    etiquetas: list[str] = []
    elemento_id: str | None = None
    fecha_limite: str | None = None
    recordatorio: Recordatorio | None = None


class ClassifyResponse(BaseModel):
    status: Status
    clasificacion: Clasificacion | None = None


SYSTEM_PROMPT = """Eres el clasificador de capturas de Synap. El usuario ha enviado un mensaje corto para apuntarlo.
Responde SOLO con un objeto JSON con estas claves:
- "tipo": "tarea" si es algo que el usuario tiene que hacer; "nota" si es información, una idea o algo para consultar. Si dudas, "nota".
- "titulo": título breve en español (máximo 100 caracteres) sacado del mensaje.
- "etiquetas": lista de etiquetas sin «#», en minúsculas, solo las que el mensaje nombra con «#» o sugiere con claridad. Lista vacía si no hay.
- "elemento_id": el id del elemento de la lista que corresponde claramente al mensaje, o null si ninguno encaja con claridad.
- "fecha_limite": "AAAA-MM-DD" solo si es una tarea y el mensaje menciona un día; si no, null.
- "recordatorio": solo si el mensaje pide expresamente que se le avise o recuerde algo: {"momento_local": "AAAA-MM-DDTHH:MM", "texto": "qué recordar"} en la hora local del usuario; si no lo pide, null. Si pide aviso sin hora, usa las 09:00.
No inventes datos que el mensaje no da."""


def build_messages(request: ClassifyRequest) -> list[dict[str, Any]]:
    elementos = "\n".join(f"- {e.id}: {e.ruta}" for e in request.elementos[:MAX_ELEMENTS]) or "(ninguno)"
    user = (
        f"Ahora es {request.ahora_local} ({request.zona_horaria}).\n"
        f"Elementos del usuario (id: ruta):\n{elementos}\n\n"
        f"Mensaje:\n{request.texto}"
    )
    return [{"role": "system", "content": SYSTEM_PROMPT}, {"role": "user", "content": user}]


def _valid_date(value: Any) -> str | None:
    if not isinstance(value, str):
        return None
    try:
        return date.fromisoformat(value).isoformat()
    except ValueError:
        return None


def _valid_moment(value: Any) -> str | None:
    if not isinstance(value, str):
        return None
    try:
        return datetime.fromisoformat(value).replace(tzinfo=None, second=0, microsecond=0).isoformat(timespec="minutes")
    except ValueError:
        return None


def parse_classification(raw: dict[str, Any], request: ClassifyRequest) -> Clasificacion | None:
    """Valida la respuesta del modelo. Lo inutilizable (tipo o título que faltan) devuelve None;
    lo que solo es dudoso (un elemento fuera de la lista, una fecha mal formada) se descarta."""
    tipo = raw.get("tipo")
    titulo = raw.get("titulo")
    if tipo not in ("tarea", "nota") or not isinstance(titulo, str) or not titulo.strip():
        return None

    ids = {e.id for e in request.elementos}
    elemento_id = raw.get("elemento_id") if raw.get("elemento_id") in ids else None

    etiquetas: list[str] = []
    for tag in raw.get("etiquetas") or []:
        if isinstance(tag, str):
            clean = re.sub(r"\s+", "-", tag.strip().lstrip("#").lower())
            if clean and clean not in etiquetas:
                etiquetas.append(clean)

    recordatorio = None
    raw_reminder = raw.get("recordatorio")
    if isinstance(raw_reminder, dict):
        momento = _valid_moment(raw_reminder.get("momento_local"))
        texto = raw_reminder.get("texto")
        if momento and isinstance(texto, str) and texto.strip():
            recordatorio = Recordatorio(momento_local=momento, texto=texto.strip()[:500])

    return Clasificacion(
        tipo=tipo,
        titulo=titulo.strip()[:200],
        etiquetas=etiquetas[:MAX_TAGS],
        elemento_id=elemento_id,
        fecha_limite=_valid_date(raw.get("fecha_limite")) if tipo == "tarea" else None,
        recordatorio=recordatorio,
    )


@router.post("/classify", response_model=ClassifyResponse)
async def classify(request: ClassifyRequest, provider: LlmProvider = Depends(get_llm_provider)) -> ClassifyResponse:
    model = request.groq_model or settings.groq_model
    try:
        raw = await provider.chat_json(build_messages(request), request.groq_api_key, model)
    except LlmInvalidCredentialsError:
        return ClassifyResponse(status="invalid_key")
    except LlmRateLimitedError:
        return ClassifyResponse(status="rate_limited")
    except LlmProviderUnavailableError:
        return ClassifyResponse(status="unavailable")

    clasificacion = parse_classification(raw, request)
    if clasificacion is None:
        return ClassifyResponse(status="unavailable")
    return ClassifyResponse(status="ok", clasificacion=clasificacion)


class TranscribeRequest(BaseModel):
    # El audio va en base64 dentro del JSON: los mensajes de voz de hasta 5 minutos pesan poco y
    # así no hace falta añadir soporte multipart al servicio.
    audio_base64: str
    nombre_fichero: str = "voz.ogg"
    groq_api_key: str


class TranscribeResponse(BaseModel):
    status: Status
    texto: str = ""


@router.post("/transcribe", response_model=TranscribeResponse)
async def transcribe(request: TranscribeRequest, provider: LlmProvider = Depends(get_llm_provider)) -> TranscribeResponse:
    try:
        audio = base64.b64decode(request.audio_base64, validate=True)
    except (binascii.Error, ValueError):
        return TranscribeResponse(status="unavailable")
    try:
        texto = await provider.transcribe(audio, request.nombre_fichero, request.groq_api_key)
    except LlmInvalidCredentialsError:
        return TranscribeResponse(status="invalid_key")
    except LlmRateLimitedError:
        return TranscribeResponse(status="rate_limited")
    except LlmProviderUnavailableError:
        return TranscribeResponse(status="unavailable")
    return TranscribeResponse(status="ok", texto=texto)
