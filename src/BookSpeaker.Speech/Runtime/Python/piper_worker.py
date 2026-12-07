# BookSpeaker Piper worker. Один процесс обслуживает оба голоса и загружает Silero ONNX один раз.
import argparse
import base64
import io
import json
import re
import sys
import wave
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parent))

from piper import PiperVoice, SynthesisConfig
from silero_homosolver_onnx import HomoSolverONNX

if hasattr(sys.stdin, "reconfigure"):
    sys.stdin.reconfigure(encoding="utf-8")
if hasattr(sys.stdout, "reconfigure"):
    sys.stdout.reconfigure(encoding="utf-8")

STRESS = "\u0301"
VOWELS = "аеёиоуыэюяАЕЁИОУЫЭЮЯ"
PLUS_RE = re.compile(r"\+([" + VOWELS + r"])")
TOKEN_RE = re.compile(
    r"[А-Яа-яЁё](?:[А-Яа-яЁё]|\u0301)*(?:[-'][А-Яа-яЁё](?:[А-Яа-яЁё]|\u0301)*)*"
)
RUSSIAN_LETTER = r"А-Яа-яЁё"


def emit(payload):
    print(json.dumps(payload, ensure_ascii=False, separators=(",", ":")), flush=True)


def convert_plus(text):
    # Плюс перед гласной — внутренняя запись ударения из Silero и личного словаря.
    return PLUS_RE.sub(
        lambda match: match.group(1)
        if match.group(1) in "ёЁ"
        else match.group(1) + STRESS,
        text,
    )


def load_user_dictionary(path):
    words = {}
    phrases = []
    if not path.exists():
        return words, phrases

    for raw in path.read_text(encoding="utf-8-sig").splitlines():
        line = raw.split("#", 1)[0].strip()
        if not line:
            continue

        if "=>" in line:
            source, replacement = (part.strip() for part in line.split("=>", 1))
            if source and replacement:
                phrases.append((source, convert_plus(replacement)))
            continue

        if "+" in line:
            key = line.replace("+", "").casefold()
            words[key] = convert_plus(line)

    return words, phrases


def restore_case(original, replacement):
    if original.isupper():
        return replacement.upper()
    if original[:1].isupper():
        return replacement[:1].upper() + replacement[1:]
    return replacement


def apply_user_dictionary(text, dictionary, phrases):
    # Контекстные правила личного словаря важнее одиночных слов.
    for source, replacement in sorted(phrases, key=lambda item: len(item[0]), reverse=True):
        pattern_parts = []
        for char in source.replace("+", ""):
            if char.isspace():
                pattern_parts.append(r"\s+")
            elif char.lower() in VOWELS:
                pattern_parts.append(r"\+?" + re.escape(char) + r"\u0301?")
            else:
                pattern_parts.append(re.escape(char))

        pattern = re.compile(
            r"(?<![" + RUSSIAN_LETTER + r"])" + "".join(pattern_parts)
            + r"(?![" + RUSSIAN_LETTER + r"])",
            re.IGNORECASE,
        )
        text = pattern.sub(
            lambda match: restore_case(match.group(0), replacement), text
        )

    if not dictionary:
        return text

    def replace_word(match):
        word = match.group(0)
        key = word.replace(STRESS, "").casefold()
        replacement = dictionary.get(key)
        return restore_case(word, replacement) if replacement else word

    return TOKEN_RE.sub(replace_word, text)


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument("--voices-json", required=True)
    parser.add_argument("--voices-dir", required=True)
    parser.add_argument("--espeak-data-dir", required=True)
    parser.add_argument("--silero-assets-dir", required=True)
    parser.add_argument("--user-dictionary", required=True)
    args = parser.parse_args()

    voices_dir = Path(args.voices_dir)
    espeak_data_dir = Path(args.espeak_data_dir)
    silero_assets_dir = Path(args.silero_assets_dir)
    dictionary_path = Path(args.user_dictionary)

    voice_definitions = json.loads(
        Path(args.voices_json).read_text(encoding="utf-8-sig")
    )
    voice_definitions = {item["id"]: item for item in voice_definitions}
    voices = {}
    user_dictionary, user_phrases = load_user_dictionary(dictionary_path)

    homosolver = HomoSolverONNX(silero_assets_dir)

    emit({
        "type": "ready",
        "automatic_stress": "ready",
        "voice_ids": list(voice_definitions.keys()),
        "dictionary_entries": len(user_dictionary) + len(user_phrases),
    })

    for line in sys.stdin:
        line = line.strip().lstrip("\ufeff")
        if not line:
            continue

        request = {}
        try:
            request = json.loads(line)
            if request.get("type") == "shutdown":
                break

            request_id = str(request["id"])
            voice_id = str(request["voice"])
            text = str(request.get("text", "")).strip()
            rate = max(-10, min(10, int(request.get("rate", 0))))

            if not text:
                raise ValueError("Text is empty.")
            if voice_id not in voice_definitions:
                raise ValueError("Unknown Piper voice: " + voice_id)

            voice = voices.get(voice_id)
            if voice is None:
                definition = voice_definitions[voice_id]
                model_path = voices_dir / definition["model"]
                config_path = voices_dir / definition["config"]
                if not model_path.is_file() or not config_path.is_file():
                    raise FileNotFoundError("Piper model or config is missing for " + voice_id)

                voice = PiperVoice.load(
                    model_path,
                    config_path=config_path,
                    use_cuda=False,
                    espeak_data_dir=espeak_data_dir,
                )
                voices[voice_id] = voice

            # Сначала контекстный Silero Homosolver, затем личный словарь.
            text = convert_plus(homosolver(text))
            text = apply_user_dictionary(text, user_dictionary, user_phrases)
            text = convert_plus(text)

            length_scale = max(0.62, min(1.42, 1.0 - rate * 0.035))
            audio_buffer = io.BytesIO()
            with wave.open(audio_buffer, "wb") as wav_file:
                voice.synthesize_wav(
                    text,
                    wav_file,
                    syn_config=SynthesisConfig(length_scale=length_scale),
                )

            wav_bytes = audio_buffer.getvalue()
            emit({
                "type": "result",
                "id": request_id,
                "ok": True,
                "sample_rate": int(voice.config.sample_rate),
                "wav_base64": base64.b64encode(wav_bytes).decode("ascii"),
                "prepared_text": text,
            })
        except Exception as exc:
            request_id = request.get("id", "") if isinstance(request, dict) else ""
            print("Piper worker error: " + str(exc), file=sys.stderr, flush=True)
            emit({
                "type": "result",
                "id": request_id,
                "ok": False,
                "error": str(exc),
            })


if __name__ == "__main__":
    try:
        main()
    except Exception as exc:
        emit({"type": "fatal", "message": str(exc)})
        raise
