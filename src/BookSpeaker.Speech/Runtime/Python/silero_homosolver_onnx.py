import json
import re
from pathlib import Path

import numpy as np
import onnxruntime as ort

from simple_bert_tokenizer import SimpleBertTokenizer


def decapitalize_stress(stressed_word):
    for idx, char in enumerate(stressed_word):
        if char.isupper():
            return stressed_word[:idx] + "+" + stressed_word[idx:].lower()
    return stressed_word


class HomoSolverONNX:
    """Silero Stress HomoSolver 1.5 with the original JIT model exported to ONNX FP16."""

    def __init__(self, assets_dir):
        self.assets_dir = Path(assets_dir)
        self.model_dir = self.assets_dir / "tokenizer"

        config = json.loads((self.assets_dir / "homosolver_config.json").read_text(encoding="utf-8"))
        self.tokenizer = SimpleBertTokenizer(tokenizer_dir=str(self.model_dir))
        self.homodict = json.loads((self.assets_dir / "homodict.json").read_text(encoding="utf-8"))
        patterns = json.loads((self.assets_dir / "phrase_patterns.json").read_text(encoding="utf-8"))
        self.compiled_phrases = {
            word: re.compile(pattern, re.IGNORECASE)
            for word, pattern in patterns.items()
        }

        self.yohomodict = {
            word: self.homodict[word]
            for word in self.homodict
            if any("ё" in variant for variant in self.homodict[word])
        }
        self.pattern = re.compile(config["pattern"], re.IGNORECASE)
        self.vowels = config["vowels"]
        self.window_size = int(config["window_size"])
        self.compiled_user_phrases = {}
        self.compiled_user_patterns = {}

        # Текстовые правила очистки полностью повторяют Silero Stress 1.5.
        self._re_remove_extra = re.compile(r"[^a-zA-Zа-яА-ЯёЁ0-9\s.!?,\-]")
        self._re_spaces = re.compile(r"\s+")
        self._re_double_dash = re.compile(r"-{2,}")
        self._re_repeat_punct = re.compile(r"([.!?])\1+")
        self._re_repeat_comma = re.compile(r",{2,}")
        self._re_space_before_punct = re.compile(r"\s+([.,!?])")
        self._re_punct_add_space = re.compile(r"([.,!?])(?=\S)")

        model_path = self.assets_dir / "homosolver.fp16.onnx"
        options = ort.SessionOptions()
        options.intra_op_num_threads = 1
        options.inter_op_num_threads = 1
        self.session = ort.InferenceSession(
            str(model_path),
            sess_options=options,
            providers=["CPUExecutionProvider"],
        )

    def __call__(self, sentence, put_stress=True, put_yo=True,
                 stress_single_vowel=True, words_to_ignore=None):
        if not (put_stress or put_yo):
            return sentence

        tagged_sentences = self._find_and_tag_homos(
            sentence, words_to_ignore=words_to_ignore
        )

        batch_starts = []
        batch_ends = []
        batch_sents = []

        starts = []
        ends = []
        words = []
        regex_preds = []
        is_neural_preds = []

        for start, end, word, word_lower, raw_mark, raw_clean in tagged_sentences:
            if raw_mark is None:
                continue

            regex_pred = None
            if word_lower in self.compiled_user_patterns:
                regex_pred = self._predict_with_pattern(
                    self.compiled_user_patterns[word_lower], raw_clean
                )
            if (regex_pred is None) and (word_lower in self.compiled_user_phrases):
                regex_pred = self._predict_with_pattern(
                    self.compiled_user_phrases[word_lower], raw_mark
                )
            if regex_pred is None and word_lower in self.compiled_phrases:
                regex_pred = self._predict_with_pattern(
                    self.compiled_phrases[word_lower], raw_mark
                )

            if regex_pred is not None:
                regex_preds.append(regex_pred)
            else:
                if word_lower not in self.homodict:
                    continue

                bert_ids = np.asarray(self.tokenizer(raw_mark), dtype=np.int64)
                homo_start = np.where(bert_ids == self.tokenizer.homo_start_id)[0][0]
                homo_end = np.where(bert_ids == self.tokenizer.homo_end_id)[0][0]
                batch_starts.append(int(homo_start))
                batch_ends.append(int(homo_end))
                batch_sents.append(bert_ids)

            starts.append(start)
            ends.append(end)
            words.append(word)
            is_neural_preds.append(regex_pred is None)

        if len(words) == 0:
            return sentence

        homosolver_preds = []
        if batch_sents:
            max_length = max(len(item) for item in batch_sents)
            batch = np.full(
                (len(batch_sents), max_length),
                self.tokenizer.pad_token_id,
                dtype=np.int64,
            )
            for index, token_ids in enumerate(batch_sents):
                batch[index, :len(token_ids)] = token_ids

            logits = self.session.run(
                ["logits"],
                {
                    "input_ids": batch,
                    "homo_starts": np.asarray(batch_starts, dtype=np.int64),
                    "homo_ends": np.asarray(batch_ends, dtype=np.int64),
                },
            )[0]
            # Эквивалент torch.round(torch.sigmoid(logits)) из оригинального Silero.
            probabilities = 1.0 / (1.0 + np.exp(-logits.astype(np.float64)))
            homosolver_preds = np.rint(probabilities).astype(np.int64).reshape(-1)

        regex_idx = 0
        homosolver_idx = 0
        word_preds = []
        for word, is_neural in zip(words, is_neural_preds):
            if is_neural:
                pred = int(homosolver_preds[homosolver_idx])
                word_pred = sorted(self.homodict[word.lower()])[pred]
                homosolver_idx += 1
            else:
                word_pred = regex_preds[regex_idx]
                regex_idx += 1
            word_preds.append(word_pred)

        stressed_sent = sentence
        offset = 0
        for start, end, word, word_pred in zip(starts, ends, words, word_preds):
            start += offset
            end += offset
            word_pred = word_pred if put_yo else word_pred.replace("ё", "е")
            n_vowels = sum(char.lower() in self.vowels for char in word_pred)
            stress_idx = word_pred.index("+")
            word_pred = word_pred.replace("+", "")
            word_pred = "".join(
                [new.lower() if old.islower() else new.upper()
                 for old, new in zip(word, word_pred)]
            )
            if (n_vowels > 1 or stress_single_vowel) and put_stress:
                word_pred = word_pred[:stress_idx] + "+" + word_pred[stress_idx:]
                offset += 1
            stressed_sent = stressed_sent[:start] + word_pred + stressed_sent[end:]

        return stressed_sent

    def _predict_with_pattern(self, pattern, text):
        match = pattern.search(text)
        if match:
            for group_name, matched_text in match.groupdict().items():
                if matched_text is not None:
                    return decapitalize_stress(group_name)
        return None

    def _find_and_tag_homos(self, sentence, words_to_ignore=None):
        words_to_ignore = words_to_ignore if words_to_ignore is not None else []
        tagged_sentences = []
        for match in self.pattern.finditer(sentence):
            start, end = match.span()
            word = match.group()
            word_lower = word.lower()
            is_homograph = (
                (
                    word_lower in self.homodict
                    or word_lower in self.compiled_phrases
                    or word_lower in self.compiled_user_phrases
                    or word_lower in self.compiled_user_patterns
                )
                and word_lower not in words_to_ignore
            )
            if is_homograph:
                raw_start_text = self._clean_text(sentence[:start], is_start=True)[
                    (-self.window_size // 2):
                ]
                raw_end_text = self._clean_text(sentence[end:], is_start=False)[
                    :(self.window_size // 2)
                ]
                raw_mark = (
                    raw_start_text + " [HOMO] " + word_lower
                    + " [/HOMO] " + raw_end_text
                ).strip()
                raw_clean = (
                    raw_start_text + " " + word_lower + " " + raw_end_text
                ).strip()
            else:
                raw_mark = None
                raw_clean = None
            tagged_sentences.append(
                (start, end, word, word_lower, raw_mark, raw_clean)
            )
        return tagged_sentences

    def _clean_text(self, text, is_start=True):
        if not text:
            return ""
        text = self._re_remove_extra.sub("", text)
        text = self._re_spaces.sub(" ", text)
        text = self._re_double_dash.sub(" - ", text)
        text = self._re_repeat_punct.sub(r"\1", text)
        text = self._re_repeat_comma.sub(",", text)
        text = self._re_space_before_punct.sub(r"\1", text)
        text = self._re_repeat_punct.sub(r"\1", text)
        text = self._re_repeat_comma.sub(",", text)
        text = self._re_punct_add_space.sub(r"\1 ", text)
        text = self._re_spaces.sub(" ", text).strip()
        if is_start:
            text = text.lstrip(" .,!?-")
            if text:
                text = text[0].upper() + text[1:].lower()
        else:
            if text:
                text = text[0] + text[1:].lower()
            if text and text[-1] not in ".!?":
                text += "."
        return text
