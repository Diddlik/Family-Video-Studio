from statistics import median

import numpy as np

from .media import MediaError, run_media, stream_of, stream_start


SAMPLE_RATE = 4000
BLOCKS_PER_SECOND = 50
SAMPLES_PER_BLOCK = SAMPLE_RATE // BLOCKS_PER_SECOND
WINDOW_SAMPLES = 256
FREQUENCY_EDGES = (62, 125, 250, 375, 500, 750, 1000, 1500, 2001)
MIN_ANCHOR_BLOCKS = 2 * BLOCKS_PER_SECOND
MAX_ANCHOR_BLOCKS = 12 * BLOCKS_PER_SECOND
MIN_PEAK_MARGIN = 0.08
PEAK_RADIUS = BLOCKS_PER_SECOND // 5
OFFSET_TOLERANCE = 2


def read_audio(source, stream, *, local=False, timeout=None):
    protocols = ("-protocol_whitelist", "file") if local else ()
    pcm = run_media(
        "ffmpeg", "-nostdin", "-xerror", *protocols, "-i", source["path"],
        "-map", f"0:{stream['index']}", "-ac", "1", "-ar", SAMPLE_RATE,
        "-c:a", "pcm_s16le", "-f", "s16le", "pipe:1", timeout=timeout,
    )
    if not pcm:
        raise MediaError("Die Tonspur enthält keine Samples.")
    return pcm


def audio_levels(pcm):
    samples = np.frombuffer(pcm, dtype="<i2")
    # Center every window on its timeline position, including the first sample.
    padding = WINDOW_SAMPLES // 2
    windows = np.lib.stride_tricks.sliding_window_view(
        np.pad(samples, (padding, padding)), WINDOW_SAMPLES,
    )[::SAMPLES_PER_BLOCK]
    weights = np.hanning(WINDOW_SAMPLES).astype(np.float32)
    frequencies = np.fft.rfftfreq(WINDOW_SAMPLES, 1 / SAMPLE_RATE)
    edges = np.searchsorted(frequencies, FREQUENCY_EDGES)
    levels = []
    for batch_start in range(0, len(windows), 4096):
        batch = windows[batch_start:batch_start + 4096]
        spectrum = np.abs(np.fft.rfft(batch * weights, axis=1))
        bands = [
            np.log1p(np.sqrt(np.mean(spectrum[:, low:high] ** 2, axis=1)) / weights.sum())
            for low, high in zip(edges[:-1], edges[1:], strict=True)
        ]
        levels.append(np.stack(bands))
    return np.concatenate(levels, axis=1)


class MasterAudio:
    def __init__(self, pcm):
        levels = audio_levels(pcm)
        self.size = levels.shape[1]
        self.fft_size = 1 << (self.size + MAX_ANCHOR_BLOCKS - 1).bit_length()
        self.spectrum = np.fft.rfft(levels, n=self.fft_size)
        self.totals = np.pad(np.cumsum(levels, axis=1, dtype=np.float64), ((0, 0), (1, 0)))
        self.squares = np.pad(np.cumsum(levels ** 2, axis=1, dtype=np.float64), ((0, 0), (1, 0)))

    def match(self, anchor):
        match = self.peaks(anchor)
        if match:
            score, start, runner_up = match
            return score, start, score - runner_up >= MIN_PEAK_MARGIN
        return None

    def peaks(self, anchor):
        size = anchor.shape[1]
        if size > self.size:
            return None
        centered = anchor - anchor.mean(axis=1, keepdims=True)
        variance = np.sum(centered ** 2, axis=1)
        active = variance > size * 0.0001
        if not active.any():
            return None
        spectrum = np.fft.rfft(centered[active, ::-1], n=self.fft_size)
        dot = np.fft.irfft(spectrum * self.spectrum[active], n=self.fft_size)
        dot = dot[:, size - 1:self.size]
        total = self.totals[active, size:] - self.totals[active, :-size]
        energy = self.squares[active, size:] - self.squares[active, :-size] - total ** 2 / size
        scores = np.mean(dot / np.sqrt(np.maximum(energy, 0.0001) * variance[active, None]), axis=0)
        start = int(np.argmax(scores))
        score = float(scores[start])
        # A short excerpt provides less evidence and needs a stronger match.
        threshold = float(np.interp(size, [MIN_ANCHOR_BLOCKS, MAX_ANCHOR_BLOCKS], [0.75, 0.55]))
        if score < threshold:
            return None
        scores[max(0, start - PEAK_RADIUS):start + PEAK_RADIUS + 1] = -1
        return score, start, float(np.max(scores))


def align_source(source, master):
    stream = stream_of(source, "audio")
    if stream is None:
        raise MediaError("Keine Tonspur für die Zuordnung vorhanden.")
    levels = audio_levels(read_audio(source, stream))
    size = min(levels.shape[1], master.size, MAX_ANCHOR_BLOCKS)
    if size < MIN_ANCHOR_BLOCKS:
        raise MediaError("Weniger als zwei Sekunden Ton für die Zuordnung.")
    last_start = levels.shape[1] - size
    anchors = sorted({index * last_start // 4 for index in range(5)})
    candidates = []
    for anchor in anchors:
        match = master.match(levels[:, anchor:anchor + size])
        if match:
            score, start, unique = match
            candidates.append((score, start - anchor, unique, anchor))
    if not candidates:
        raise MediaError("Kein ausreichend ähnlicher Tonabschnitt im Master-Ton.")

    strong = [match for match in candidates if match[2]]
    score, blocks, _, _ = max(strong or candidates)
    agreeing = [other for _, other, _, _ in strong if abs(other - blocks) <= OFFSET_TOLERANCE]
    if agreeing:
        blocks = median(agreeing)
    offset = blocks / BLOCKS_PER_SECOND - stream_start(source, stream)
    source.update(offset_seconds=round(offset, 6), correlation=round(min(score, 1.0), 3))
    if not strong:
        raise MediaError("Ähnlich starke Treffer an mehreren Stellen im Master-Ton.")
    if len(agreeing) < len(strong):
        raise MediaError("Die Tonanker ergeben unterschiedliche Offsets.")
    available_anchors = [anchor for anchor in anchors if 0 <= anchor + blocks <= master.size - size]
    if (len(agreeing) == 1 and len(available_anchors) > 1
            and available_anchors[-1] - available_anchors[0] >= size):
        raise MediaError("Nur ein Tonanker bestätigt die Zuordnung.")
    source["status"] = "aligned"


def master_audio(files):
    parts = []
    elapsed = 0.0
    for source in files:
        if "error" in source:
            raise MediaError(f"{source['path']}: {source['error']}")
        stream = stream_of(source, "audio")
        if stream is None:
            raise MediaError(f"{source['path']}: Keine Tonspur für den Master-Ton vorhanden.")
        pcm = read_audio(source, stream)
        duration = len(pcm) / (2 * SAMPLE_RATE)
        source.update(
            status="reference",
            offset_seconds=round(elapsed - stream_start(source, stream), 6),
            master_start_seconds=round(elapsed, 6),
            master_duration_seconds=round(duration, 6),
        )
        parts.append(pcm)
        elapsed += duration
    return MasterAudio(b"".join(parts))


def synchronize(master_name, recordings):
    try:
        master = master_audio(recordings[master_name])
    except MediaError as error:
        for files in recordings.values():
            for source in files:
                source.update(status="uncertain", reason=f"Master-Ton nicht lesbar: {error}")
                source["offset_seconds"] = None
        return False

    for name, files in recordings.items():
        if name == master_name:
            continue
        for source in files:
            source.update(status="uncertain", offset_seconds=None)
            try:
                if "error" in source:
                    raise MediaError(source["error"])
                align_source(source, master)
            except MediaError as error:
                source["reason"] = str(error)
    return True
