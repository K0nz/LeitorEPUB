#!/usr/bin/env python3
"""Worker persistente de voz Kokoro para o Leitor EPUB.

Carrega o modelo ONNX e o arquivo de vozes uma única vez e atende pedidos
JSON por linha em stdin, respondendo também em JSON por linha em stdout.
O áudio de cada pedido é gravado em um WAV temporário e devolvido ao app.

Este arquivo é executado pelo aplicativo com o Python do ambiente virtual
criado por instalar-voz-neural.ps1.
"""

import argparse
import json
import os
import sys
import tempfile
import wave

# Mantém stdout limpo para o protocolo JSON.
PROTOCOL_OUT = sys.stdout
sys.stdout = sys.stderr

import numpy as np  # noqa: E402
from kokoro_onnx import Kokoro  # noqa: E402


def emit(payload):
    PROTOCOL_OUT.write(json.dumps(payload, ensure_ascii=False) + "\n")
    PROTOCOL_OUT.flush()


def prepare_audio(samples, sample_rate):
    """Normaliza o volume e suaviza início/fim para não estalar."""
    audio = np.asarray(samples, dtype=np.float32)
    if audio.ndim > 1:
        audio = audio.reshape(-1)
    peak = float(np.max(np.abs(audio))) if audio.size else 0.0
    if peak > 0.001:
        target = 0.86
        gain = min(2.5, target / peak)
        audio = audio * gain
    np.clip(audio, -0.96, 0.96, out=audio)
    fade = min(int(sample_rate * 0.006), audio.size // 4)
    if fade > 0:
        ramp = np.linspace(0.0, 1.0, fade, dtype=np.float32)
        audio[:fade] *= ramp
        audio[-fade:] *= ramp[::-1]
    return np.rint(audio * 32767.0).astype("<i2")


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument("--model", required=True)
    parser.add_argument("--voices", required=True)
    parser.add_argument("--work-dir", default="")
    args = parser.parse_args()

    work_dir = args.work_dir or tempfile.mkdtemp(prefix="leitor-epub-kokoro-")
    os.makedirs(work_dir, exist_ok=True)

    if not os.path.isfile(args.model):
        raise FileNotFoundError("Modelo Kokoro não encontrado: " + args.model)
    if not os.path.isfile(args.voices):
        raise FileNotFoundError("Arquivo de vozes Kokoro não encontrado: " + args.voices)

    kokoro = Kokoro(args.model, args.voices)
    emit({"ready": True, "engine": "kokoro"})

    for line in sys.stdin:
        line = line.strip()
        if not line:
            continue
        request_id = None
        try:
            request = json.loads(line)
            request_id = request.get("id")
            text = (request.get("text") or "").strip()
            voice = request.get("voice") or ""
            lang = request.get("lang") or "en-us"
            speed = float(request.get("speed") or 1.0)
            if not text:
                raise ValueError("Texto vazio.")
            speed = max(0.25, min(3.0, speed))

            samples, sample_rate = kokoro.create(
                text, voice=voice, speed=speed, lang=lang, trim=True
            )
            pcm = prepare_audio(samples, int(sample_rate))
            duration = len(pcm) / float(sample_rate)
            output = os.path.join(work_dir, "kokoro-%s.wav" % (request_id if request_id is not None else "out"))
            with wave.open(output, "wb") as wav:
                wav.setnchannels(1)
                wav.setsampwidth(2)
                wav.setframerate(int(sample_rate))
                wav.writeframes(pcm.tobytes())
            emit({
                "id": request_id,
                "ok": True,
                "path": output,
                "duration": round(duration, 4),
                "sample_rate": int(sample_rate),
            })
        except Exception as exc:  # devolve o erro para o app mostrar no aviso
            emit({"id": request_id, "ok": False, "error": "%s: %s" % (type(exc).__name__, exc)})


if __name__ == "__main__":
    main()
