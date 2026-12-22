# Text-to-speech voice models

The "read note aloud" feature synthesizes speech using [Piper](https://github.com/rhasspy/piper)
voice models, pulled from the [rhasspy/piper-voices](https://huggingface.co/rhasspy/piper-voices)
collection on Hugging Face at Docker image build time (see `src/StudyLife.Server/Dockerfile`) -
not checked into this repository. Languages without a baked-in voice fall back to the browser's
own Web Speech API client-side, so the feature works for every supported UI language either way.

## Baked into the default image

| Language | Voice | Key | License |
|---|---|---|---|
| German (de) | [de_DE-thorsten-low](https://huggingface.co/rhasspy/piper-voices/tree/main/de/de_DE/thorsten/low) | `de` | [CC0](https://github.com/thorstenMueller/Thorsten-Voice) - public domain, no conditions |
| English (en) | [en_US-ljspeech-high](https://huggingface.co/rhasspy/piper-voices/tree/main/en/en_US/ljspeech/high) | `en` | Public domain ([LJ Speech](https://keithito.com/LJ-Speech-Dataset/)), no conditions |
| British English (en-GB) | [en_GB-cori-high](https://huggingface.co/rhasspy/piper-voices/tree/main/en/en_GB/cori/high) | `en-gb` | Public domain (recordings from [LibriVox](https://librivox.org)), no conditions |
| French (fr) | [fr_FR-siwis-medium](https://huggingface.co/rhasspy/piper-voices/tree/main/fr/fr_FR/siwis/medium) | `fr` | [CC-BY 4.0](https://creativecommons.org/licenses/by/4.0/) - **attribution required**: dataset SIWIS, [Edinburgh DataShare](https://datashare.is.ed.ac.uk/handle/10283/2353). Fine-tuned from a model trained on Hi-Fi TTS speaker 92 ([CC BY 4.0](https://www.openslr.org/109/)); the attribution text is in the README licence section |

Only these voices are baked into the image today (about 340 MB together) - see the Dockerfile
comment for why (image size trade-off). The other languages with an available Piper voice (see the
table below) are a possible future addition; each would need the same license check before being
added. Every file is pinned to an exact rhasspy/piper-voices commit and checked against a sha256
in the Dockerfile. The French voice needs Piper 1.5 or newer according to its model card (it was
trained with the MRD and SDP options); StudyLife's own ONNX runner (`StudyLife.Tts`) loads and
synthesizes it, which `PiperVoiceSynthesisTests` checks against the real files.

The previous English voice, `en_US-amy-low`, is CC-BY-SA-4.0 and was replaced by the public-domain
LJ Speech voice, so the image carries no share-alike model any more.

### Language to voice

The note reader asks `GET /api/notes/{id}/tts?lang=...`; `PiperVoiceRegistry.VoiceKey` turns the
tag into the file pair `{key}.onnx` + `{key}.onnx.json` in the voices directory. The product's
language codes map to the voice of the same key (`de`, `en`, `fr`, ...). The one regional voice is
British English: the tag `en-GB` (also `en_GB`, any case) selects `en-gb`, and falls back to the
`en` voice when `en-gb` is not installed. The web client sends its UI language code, which has no
region, except for one setting: while the UI language is English, the Notes page offers "English
voice: American / British" next to the read-aloud button (a radio group, kept per device in
localStorage under `studylife-english-voice`, default American). Choosing British makes the client
request `lang=en-GB`; the mapping is the pure `EnglishVoices.RequestLanguage` in
`StudyLife.Client/Services/EnglishVoice.cs`. No other language has a variant.

## Available but not yet baked in (Web Speech API fallback covers these today)

Besides the voices above, a Piper voice exists on Hugging Face for: es, it, pt, nl, da,
sv, fi, el, pl, cs, sk, hu, ro, bg, sl, lv, uk, ru (21 of the app's 27 languages total, including
de/en/fr above). No Piper voice exists (as of this writing) for: hr, et, lt, mt, ga - the Web Speech
API fallback is the only option for these regardless of future additions, unless a suitable model
appears upstream.

## Caching

`TtsController` caches synthesized audio in the app's existing `IDistributedCache` (in-memory by
default, Redis in the horizontally-scaled deployment - the same instance already used elsewhere,
see `docs/ARCHITECTURE.md`), keyed by a SHA-256 hash of the exact synthesized text + language,
**not** the note ID. Two practical effects of that choice:

- Editing a note produces a different hash automatically, so the cache never serves stale audio
  for edited content - no explicit invalidation code needed.
- Re-reading an unchanged note (or clicking "Vorlesen" again) skips phonemization + ONNX
  inference entirely. Measured locally (linux/amd64, single-container): a cold request for a
  ~318KB/~10s note took **1.16s**; the identical warm request took **10ms** - about **115x**
  faster, and byte-identical to the cold response.

Entries expire after 24h (`TtsController.CacheTtl`) - long enough to cover same-day re-reads,
short enough that a single-container deployment's in-memory cache doesn't accumulate audio blobs
indefinitely on Raspberry-Pi-class hardware.
