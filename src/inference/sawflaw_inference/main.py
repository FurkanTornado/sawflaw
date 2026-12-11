from fastapi import FastAPI, HTTPException

app = FastAPI(title="SawFlaw Inference")


@app.get("/healthz")
def health() -> dict[str, str]:
    return {"status": "ok"}


@app.post("/internal/analyze", status_code=503)
def analyze() -> None:
    raise HTTPException(status_code=503, detail="No inference model is configured.")
