FROM python:3.12-slim

WORKDIR /app

COPY requirements.txt .
RUN pip install --no-cache-dir -r requirements.txt

# El modelo de embeddings va dentro de la imagen: descargarlo de Hugging Face en cada arranque dejaba
# synap-ai colgado en producción cuando el Hub tardaba o no respondía. Tiene que coincidir con
# `embedding_model` de app/core/config.py. La segunda carga, ya sin red, comprueba que la caché sirve.
ARG EMBEDDING_MODEL=sentence-transformers/paraphrase-multilingual-MiniLM-L12-v2
ENV FASTEMBED_CACHE_PATH=/app/.fastembed_cache
RUN python -c "from fastembed import TextEmbedding; TextEmbedding(model_name='${EMBEDDING_MODEL}')" \
 && HF_HUB_OFFLINE=1 python -c "from fastembed import TextEmbedding; TextEmbedding(model_name='${EMBEDDING_MODEL}')"
ENV HF_HUB_OFFLINE=1

COPY . .

EXPOSE 8000

# Margen de arranque para cargar el modelo en memoria; los fallos dentro de start-period no cuentan.
HEALTHCHECK --interval=30s --timeout=3s --start-period=120s --retries=3 \
    CMD python -c "import urllib.request; urllib.request.urlopen('http://localhost:8000/health')" || exit 1

CMD ["uvicorn", "main:app", "--host", "0.0.0.0", "--port", "8000"]
