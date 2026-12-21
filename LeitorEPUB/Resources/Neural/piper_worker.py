#!/usr/bin/env python3
"""Worker persistente de voz Piper para o Leitor EPUB.

Lê pedidos JSON, uma linha por pedido, em stdin e responde em stdout também
com uma linha JSON por pedido. O modelo fica carregado entre os pedidos para
que a leitura comece rápido e não haja atraso a cada frase.

Este arquivo é executado pelo aplicativo com o Python do ambiente virtual
criado por instalar-voz-neural.ps1. Não depende de nada além de piper-tts.
"""

import argparse
import json
import os
import sys
import tempfile
import wave

# A biblioteca pode escrever avisos em stdout; reserva o stdout de verdade
# para o protocolo JSON e manda o resto para stderr.
PROTOCOL_OUT = sys.stdout
sys.stdout = sys.stderr

from piper_tts import PiperVoice, SynthesisConfig  # noqa: E402


def emit(payload):
    PROTOCOL_OUT.write(json.dumps(payload, ensure_ascii=False) + "\n")
    PROTOCOL_OUT.flush()


def save_wav(path, pcm_bytes, sample_rate):
    with wave.open(path, "wb") as wav:
        wav.setnchannels(1)
        wav.setsampwidth(2)
        wav.setframerate(sample_rate)
        wav.writeframes(pcm_bytes)


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument("--work-dir", default="")
    args = parser.parse_args()

    work_dir = args.work_dir or tempfile.mkdtemp(prefix="leitor-epub-piper-")
    os.makedirs(work_dir, exist_ok=True)
    voices = {}
    emit({"ready": True, "engine": "piper"})

    for line in sys.stdin:
        line = line.strip()
        if not line:
            continue
        request_id = None
        try:
            request = json.loads(line)
            request_id = request.get("id")
            text = (request.get("text") or "").strip()
            model_path = request.get("model") or ""
            speed = float(request.get("speed") or 1.0)
            if not text:
                raise ValueError("Texto vazio.")
            if not model_path or not os.path.isfile(model_path):
                raise FileNotFoundError("Modelo Piper não encontrado: " + str(model_path))

            voice = voices.get(model_path)
            if voice is None:
                voice = PiperVoice.load(model_path)
                voices[model_path] = voice

            speed = max(0.25, min(3.0, speed))
            config = SynthesisConfig(
                length_scale=1.0 / speed,
                normalize_audio=True,
                volume=0.9,
            )
            pcm = bytearray()
            for chunk in voice.synthesize(text, syn_config=config):
                pcm.extend(chunk.audio_int16_bytes)
            if not pcm:
                raise RuntimeError("O Piper não gerou áudio.")

            sample_rate = int(voice.config.sample_rate)
            frame_bytes = 2
            duration = len(pcm) / frame_bytes / sample_rate
            output = os.path.join(work_dir, "piper-%s.wav" % (request_id if request_id is not None else "out"))
            save_wav(output, bytes(pcm), sample_rate)
            emit({
                "id": request_id,
                "ok": True,
                "path": output,
                "duration": round(duration, 4),
                "sample_rate": sample_rate,
            })
        except Exception as exc:  # devolve o erro para o app mostrar no aviso
            emit({"id": request_id, "ok": False, "error": "%s: %s" % (type(exc).__name__, exc)})


if __name__ == "__main__":
    main()
