ARG PYTHON_IMAGE=python:3.11-slim-bookworm
FROM ${PYTHON_IMAGE}
ARG MEDIA_PATH
ENV PYTHONDONTWRITEBYTECODE=1 PYTHONUNBUFFERED=1 HOME=/tmp
WORKDIR /app
RUN apt-get update && apt-get install -y --no-install-recommends libgl1 libglib2.0-0 \
 && rm -rf /var/lib/apt/lists/*
COPY src/inference/requirements.txt /app/requirements.txt
RUN pip install --no-cache-dir torch torchvision --index-url https://download.pytorch.org/whl/cpu \
 && pip install --no-cache-dir -r requirements.txt
COPY src/inference/sawflaw_inference/ /app/sawflaw_inference/
RUN test -n "$MEDIA_PATH" && mkdir -p "$MEDIA_PATH" && chown 1654:1654 "$MEDIA_PATH"
USER 1654:1654
CMD ["sh", "-c", "exec uvicorn sawflaw_inference.main:app --host 0.0.0.0 --port \"$INFERENCE_PORT\" --workers 1"]
