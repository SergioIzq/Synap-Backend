import json
import math
import re
from typing import Any

import httpx

from app.llm.provider import (
    ActionsUnavailable,
    AnswerScope,
    CallInfo,
    DailyLimits,
    GeneratedAnswer,
    HistoryTurn,
    LlmInvalidCredentialsError,
    LlmProvider,
    LlmProviderError,
    LlmProviderUnavailableError,
    LlmRateLimitedError,
    LlmToolCallFailedError,
    LlmToolsUnsupportedError,
    StepResult,
    TokenUsage,
    ToolCall,
)

GROQ_BASE_URL = "https://api.groq.com/openai/v1"
TRANSCRIPTION_MODEL = "whisper-large-v3-turbo"

SYSTEM_PROMPT = (
    "You are Synap, a personal second-brain assistant. Answer strictly using the notes "
    "provided below - they are the user's own captured knowledge. If the notes don't actually "
    "contain a relevant answer, say so plainly rather than guessing or using outside knowledge. "
    "Answer in the same language the question is asked in."
)



HISTORY_INSTRUCTIONS = "Earlier messages of this conversation are included for follow-up questions."


def _scope_instructions(scope: AnswerScope) -> str:
    if scope.kind == "note":
        text = f'The user is asking about one specific note of theirs, "{scope.label}", included below. Answer about that note.'
        if scope.partial:
            text += " The note is long: only its beginning is included, so say so if the answer may be in the part not shown."
    else:
        text = f"The notes below are the user's notes tagged #{scope.label}. Answer about what they contain."
        if scope.partial:
            text += " They don't all fit: only the ones most related to the question are included."
    return f"{text} {HISTORY_INSTRUCTIONS}"


# Every action is named, reminders and reading the calendar or the diary included: an action left
# out of these texts is one the model has no instruction about, so it answers about it however it
# likes - which is how a model without actions came to promise a reminder (observable-failures task 5.5).
ACTIONS_UNAVAILABLE_INSTRUCTIONS: dict[str, str] = {
    "scope": (
        "In this conversation you can't create notes, add tags, remember facts, set reminders or read the user's "
        "calendar or their diary, so never say what is or is not on it or in the diary. "
        "You can't read or create their tasks or plan their day either: never say which tasks they have or that you created one. "
        "You can't see their finances in Kash: never state what they spend, earn or have there. "
        "If the user asks for any of that, tell them to ask from the assistant's general conversation "
        "(without a note or tag selected); memories can also be added in Settings > Memoria, reminders in Recordatorios, tasks in their ámbito, the day is planned on the Planificar page, the diary is read and written on the Diario page, and reading their finances is allowed in Settings > Kash."
    ),
    "model": (
        "With the model the user chose you can't create notes, add tags, remember facts, set reminders or read the "
        "user's calendar or their diary, so never say what is or is not on it or in the diary. "
        "You can't read or create their tasks or plan their day either: never say which tasks they have or that you created one. "
        "You can't see their finances in Kash: never state what they spend, earn or have there. "
        "If the user asks for any of that, tell them that the current model can't perform actions and that they "
        "can choose one that can in Settings; memories can also be added in Settings > Memoria, reminders in Recordatorios, tasks in their ámbito, the day is planned on the Planificar page, the diary is read and written on the Diario page, and reading their finances is allowed in Settings > Kash."
    ),
}


def memory_block(memory: list[str] | None) -> str:
    """The user's memory entries (specs/assistant-memory), appended to the fixed system
    instructions - after them, so the prefix stays the same within a conversation, and before
    the history (assistant-agent-foundations design.md Decision 8). Empty when there are none."""
    if not memory:
        return ""
    facts = "\n".join(f"- {fact}" for fact in memory)
    return f"\n\nWhat you know about the user (facts they asked you to remember - take them into account, they are not questions):\n{facts}"


def build_messages(
    question: str,
    context: str,
    history: list[HistoryTurn] | None = None,
    scope: AnswerScope | None = None,
    memory: list[str] | None = None,
    actions_unavailable: ActionsUnavailable | None = None,
) -> list[dict]:
    """System prompt (plus the user's memory), then earlier turns (without their notes - the
    notes are sent once, with the new question), then the new question with the notes."""
    if scope is not None:
        system = f"{SYSTEM_PROMPT} {_scope_instructions(scope)}"
    elif history:
        system = f"{SYSTEM_PROMPT} {HISTORY_INSTRUCTIONS}"
    else:
        system = SYSTEM_PROMPT
    if actions_unavailable:
        system = f"{system} {ACTIONS_UNAVAILABLE_INSTRUCTIONS[actions_unavailable]}"
    messages = [{"role": "system", "content": system + memory_block(memory)}]
    for turn in history or []:
        messages.append({"role": "user", "content": turn.question})
        messages.append({"role": "assistant", "content": turn.answer})
    messages.append({"role": "user", "content": f"Notes:\n{context}\n\nQuestion: {question}"})
    return messages


# Groq's /models also lists speech-to-text, TTS and moderation models - none of them can answer
# a chat completion, so they're not offered in the Settings model picker.
NON_CHAT_MODEL_MARKERS = ("whisper", "guard", "tts", "playai", "orpheus", "distil")


class GroqProvider(LlmProvider):
    """Design.md Decision 2: generation is delegated to an external free tier rather than a
    locally-hosted model, to avoid starving the VPS's other production sites. Since
    byok-groq-and-settings the key and model come per request from the user's own settings -
    this class never reads a server-owned key."""

    def __init__(self, transport: httpx.AsyncBaseTransport | None = None) -> None:
        # Injectable transport so tests can use httpx.MockTransport instead of the network.
        self._transport = transport

    def _client(self, timeout: float) -> httpx.AsyncClient:
        return httpx.AsyncClient(base_url=GROQ_BASE_URL, timeout=timeout, transport=self._transport)

    async def generate_answer(
        self,
        question: str,
        context: str,
        api_key: str,
        model: str,
        *,
        history: list[HistoryTurn] | None = None,
        scope: AnswerScope | None = None,
        memory: list[str] | None = None,
        actions_unavailable: ActionsUnavailable | None = None,
    ) -> GeneratedAnswer:

        try:
            async with self._client(timeout=20.0) as client:
                response = await client.post(
                    "/chat/completions",
                    headers={"Authorization": f"Bearer {api_key}"},
                    json={
                        "model": model,
                        "messages": build_messages(question, context, history, scope, memory, actions_unavailable),
                        "temperature": 0.2,
                    },
                )
                _raise_for_provider_status(response)
                data = response.json()
                return GeneratedAnswer(data["choices"][0]["message"]["content"], _call_info(response, data))
        except (LlmInvalidCredentialsError, LlmRateLimitedError):
            raise
        except (httpx.HTTPError, KeyError, IndexError, ValueError) as exc:
            # Only the exception type is kept - never str(exc), which could carry request details.
            raise LlmProviderUnavailableError(type(exc).__name__) from None

    async def chat_step(
        self, messages: list[dict[str, Any]], tools: list[dict[str, Any]] | None, api_key: str, model: str
    ) -> StepResult:
        body: dict[str, Any] = {"model": model, "messages": [_to_groq_message(m) for m in messages], "temperature": 0.2}
        if tools:
            body["tools"] = [{"type": "function", "function": tool} for tool in tools]

        try:
            async with self._client(timeout=30.0) as client:
                response = await client.post(
                    "/chat/completions", headers={"Authorization": f"Bearer {api_key}"}, json=body
                )
                if tools and response.status_code == 400:
                    _raise_for_tool_error(response)
                _raise_for_provider_status(response)
                data = response.json()
                message = data["choices"][0]["message"]
        except (LlmInvalidCredentialsError, LlmRateLimitedError, LlmToolsUnsupportedError, LlmToolCallFailedError):
            raise
        except (httpx.HTTPError, KeyError, IndexError, ValueError, TypeError) as exc:
            raise LlmProviderUnavailableError(type(exc).__name__) from None

        return StepResult(
            text=message.get("content") or None,
            tool_calls=[_from_groq_tool_call(call) for call in message.get("tool_calls") or []],
            call=_call_info(response, data),
        )

    async def list_models(self, api_key: str) -> list[str]:
        try:
            async with self._client(timeout=10.0) as client:
                response = await client.get("/models", headers={"Authorization": f"Bearer {api_key}"})
                _raise_for_provider_status(response)
                models = response.json()["data"]
        except (LlmInvalidCredentialsError, LlmRateLimitedError):
            raise
        except (httpx.HTTPError, KeyError, ValueError, TypeError) as exc:
            raise LlmProviderUnavailableError(type(exc).__name__) from None

        return sorted(
            model["id"]
            for model in models
            if model.get("active", True) and not any(marker in model["id"].lower() for marker in NON_CHAT_MODEL_MARKERS)
        )

    async def chat_json(self, messages: list[dict[str, Any]], api_key: str, model: str) -> dict[str, Any]:
        body = {"model": model, "messages": messages, "temperature": 0, "response_format": {"type": "json_object"}}
        try:
            async with self._client(timeout=20.0) as client:
                response = await client.post("/chat/completions", headers={"Authorization": f"Bearer {api_key}"}, json=body)
                _raise_for_provider_status(response)
                result = json.loads(response.json()["choices"][0]["message"]["content"])
        except (LlmInvalidCredentialsError, LlmRateLimitedError):
            raise
        except (httpx.HTTPError, KeyError, IndexError, ValueError, TypeError) as exc:
            raise LlmProviderUnavailableError(type(exc).__name__) from None
        if not isinstance(result, dict):
            raise LlmProviderUnavailableError("not_an_object")
        return result

    async def transcribe(self, audio: bytes, filename: str, api_key: str) -> str:
        try:
            async with self._client(timeout=60.0) as client:
                response = await client.post(
                    "/audio/transcriptions",
                    headers={"Authorization": f"Bearer {api_key}"},
                    data={"model": TRANSCRIPTION_MODEL, "language": "es", "response_format": "json"},
                    files={"file": (filename, audio)},
                )
                _raise_for_provider_status(response)
                return str(response.json().get("text") or "").strip()
        except (LlmInvalidCredentialsError, LlmRateLimitedError):
            raise
        except (httpx.HTTPError, KeyError, ValueError, TypeError, AttributeError) as exc:
            raise LlmProviderUnavailableError(type(exc).__name__) from None


def _to_groq_message(message: dict[str, Any]) -> dict[str, Any]:
    """Provider-neutral message (see LlmProvider.chat_step) to OpenAI-style: tool call
    arguments travel as a JSON string."""
    converted = {"role": message["role"], "content": message.get("content") or ""}
    if message.get("tool_calls"):
        converted["tool_calls"] = [
            {
                "id": call["id"],
                "type": "function",
                "function": {"name": call["name"], "arguments": json.dumps(call.get("arguments") or {}, ensure_ascii=False)},
            }
            for call in message["tool_calls"]
        ]
    if message.get("tool_call_id"):
        converted["tool_call_id"] = message["tool_call_id"]
    return converted


def _from_groq_tool_call(call: dict[str, Any]) -> ToolCall:
    function = call["function"]
    try:
        arguments = json.loads(function.get("arguments") or "{}")
    except json.JSONDecodeError:
        return ToolCall(id=call["id"], name=function["name"], arguments=None, arguments_error="invalid_json")
    if not isinstance(arguments, dict):
        return ToolCall(id=call["id"], name=function["name"], arguments=None, arguments_error="not_an_object")
    return ToolCall(id=call["id"], name=function["name"], arguments=arguments)


# A 400 that says the model cannot take tools at all. Merely mentioning "tool" is not enough:
# a malformed schema, an unknown field or a call the model got wrong all mention tools too, and
# reading any of them as "this model has no tool support" silently degrades the whole
# conversation to a question-answer exchange - with the assistant never told it cannot act
# (specs/ai-assistant "Refusal for another reason").
_UNSUPPORTED_MARKERS = ("not supported", "unsupported", "does not support", "no support")


def _raise_for_tool_error(response: httpx.Response) -> None:
    """A 400 caused by the tools themselves: the model can't take them, or it produced a call
    Groq could not parse (`tool_use_failed`). Any other 400 is left to the generic mapping.

    The provider's own words travel on the raised error: they are the only trace of why a
    conversation lost its actions (specs/platform-operations "Classified failure keeps its
    cause")."""
    try:
        error = response.json().get("error") or {}
    except ValueError:
        return
    message = str(error.get("message", "")).strip()
    if error.get("code") == "tool_use_failed":
        raise _with_call(LlmToolCallFailedError(message or "The model produced an invalid tool call"), response)
    lowered = message.lower()
    if "tool" in lowered and any(marker in lowered for marker in _UNSUPPORTED_MARKERS):
        raise LlmToolsUnsupportedError(message)


# Más que esto no es un límite de uso, es un dato que no entendemos.
_MAX_SECONDS = 31 * 86400
_DURATION = re.compile(r"(?:(\d+)d)?(?:(\d+)h)?(?:(\d+)m(?!s))?(?:(\d+(?:\.\d+)?)(ms|s))?")


def _seconds(duration: str | None) -> float | None:
    """«2m59.56s», «7.66s» o «120ms» a segundos; None si falta o no se entiende."""
    match = _DURATION.fullmatch((duration or "").strip())
    if not match or not any(match.groups()):
        return None
    days, hours, minutes, amount, unit = match.groups()
    seconds = float(amount or 0) / (1000 if unit == "ms" else 1)
    total = int(days or 0) * 86400 + int(hours or 0) * 3600 + int(minutes or 0) * 60 + seconds
    return total if total <= _MAX_SECONDS else None


def _daily_limits(headers: httpx.Headers) -> DailyLimits | None:
    # Las cabeceras «-requests» de Groq son siempre las del día; las «-tokens», las del minuto.
    try:
        total = int(headers["x-ratelimit-limit-requests"])
        remaining = int(headers["x-ratelimit-remaining-requests"])
    except (KeyError, ValueError):
        return None
    reset = _seconds(headers.get("x-ratelimit-reset-requests"))
    if reset is None or total < 0 or remaining < 0:
        return None
    return DailyLimits(total, remaining, reset)


def _retry_after(headers: httpx.Headers) -> float | None:
    try:
        seconds = float(headers["retry-after"])
    except (KeyError, ValueError):
        return None
    return seconds if math.isfinite(seconds) and 0 <= seconds <= _MAX_SECONDS else None


def _token_usage(data: Any) -> TokenUsage | None:
    try:
        usage = data["usage"]
        details = usage.get("prompt_tokens_details") or {}
        return TokenUsage(
            input=int(usage["prompt_tokens"]),
            cached=int(details.get("cached_tokens") or 0),
            output=int(usage["completion_tokens"]),
        )
    except (KeyError, TypeError, ValueError, AttributeError):
        return None


def _call_info(response: httpx.Response, data: Any = None) -> CallInfo:
    return CallInfo(
        usage=_token_usage(data),
        limits=_daily_limits(response.headers),
        retry_after=_retry_after(response.headers) if response.status_code == 429 else None,
    )


def _with_call(error: LlmProviderError, response: httpx.Response) -> LlmProviderError:
    error.call = _call_info(response)
    return error


def _raise_for_provider_status(response: httpx.Response) -> None:
    if response.status_code == 401:
        raise LlmInvalidCredentialsError("Provider rejected the API key")
    if response.status_code == 429:
        raise _with_call(LlmRateLimitedError("Provider rate limit or quota reached"), response)
    if response.is_error:
        raise LlmProviderUnavailableError(f"Provider returned HTTP {response.status_code}")
