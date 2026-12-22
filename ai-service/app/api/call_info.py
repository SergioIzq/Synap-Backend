from typing import Any

from pydantic import BaseModel

from app.llm.provider import CallInfo


class UsageInfo(BaseModel):
    input_tokens: int
    cached_tokens: int
    output_tokens: int


class LimitsInfo(BaseModel):
    requests_total: int
    requests_remaining: int
    reset_seconds: float


class CallFields(BaseModel):
    """Lo que las respuestas de /step y /ask añaden sobre su petición al proveedor. Opcional: la API
    puede ser más antigua que este servicio, o al revés."""

    usage: UsageInfo | None = None
    limits: LimitsInfo | None = None
    retry_after: float | None = None


def call_fields(call: CallInfo) -> dict[str, Any]:
    usage, limits = call.usage, call.limits
    return {
        "usage": usage and UsageInfo(input_tokens=usage.input, cached_tokens=usage.cached, output_tokens=usage.output),
        "limits": limits
        and LimitsInfo(
            requests_total=limits.requests_total,
            requests_remaining=limits.requests_remaining,
            reset_seconds=limits.reset_seconds,
        ),
        "retry_after": call.retry_after,
    }
