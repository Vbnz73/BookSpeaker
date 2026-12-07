# BookSpeaker — third-party notices

This folder accompanies the personal-use BookSpeaker Windows x64 installer. It identifies bundled components and their upstream licences. The corresponding licence texts and source archives are included beside this file where applicable.

## Speech engine and phonemizer

- **Piper TTS 1.8.0** — GPL-3.0-or-later. Python package and bundled native Piper/eSpeak phonemizer components. Upstream: https://github.com/OHF-Voice/piper1-gpl and https://pypi.org/project/piper-tts/1.8.0/
- **eSpeak NG 1.52.0** — GPL-3.0. Its Russian phoneme and dictionary data are used by Piper. Upstream: https://github.com/espeak-ng/espeak-ng
- **Modified Russian eSpeak data** — based on the Russian Piper/eSpeak work by mitrokun. Upstream source and explanation: https://github.com/mitrokun/espeak-ng-data. The compiled data shipped with BookSpeaker are intended for the bundled Russian Piper voices; they must not be substituted into unrelated Piper models.
- **Mari voice model** (ru_RU-mari-medium_epoch5699) and **Sushkov V4 / Dedok** (ru_RU-sushkov_v4-medium) — Apache License 2.0, from https://huggingface.co/rraaww/ru_piper

## Russian stress and homograph resolution

- **Silero Stress 1.5** — MIT License, Copyright (c) 2020-present Silero Team. Upstream: https://github.com/snakers4/silero-stress
- The bundled homosolver.fp16.onnx is an FP16 ONNX conversion of the Silero Stress Russian homograph-resolution model. The accompanying ONNX wrapper and tokenizer adapter are included in the BookSpeaker source tree. PyTorch is not included in the runtime.

## Python runtime and packages

- **Python 3.12.10 embeddable x64** — Python Software Foundation License. The upstream licence is included as Python-LICENSE.txt. https://www.python.org/
- **NumPy 2.5.5** — BSD 3-Clause.
- **ONNX Runtime 1.32.0** — MIT.
- **FlatBuffers 25.12.19** — Apache License 2.0.
- **protobuf 7.36.2** — BSD 3-Clause.
- **packaging 26.4** — Apache License 2.0.
- **pathvalidate 3.3.1** — MIT.

## Windows audio

- **NAudio 2.2.1** — MIT License. https://github.com/naudio/NAudio

## BookSpeaker components

- piper_worker.py, silero_homosolver_onnx.py, and simple_bert_tokenizer.py are included in the BookSpeaker source tree. The Python worker is distributed alongside Piper under GPL-3.0-or-later; the tokenizer adapter retains the Silero Stress attribution above.
- The WPF application and its C# integration are separate from the Python worker and communicate with it through a local JSON-lines process interface.

The licence texts and source archives in this folder are provided for attribution and corresponding-source reference. No network connection is required by BookSpeaker after installation.
