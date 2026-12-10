"""Capture provider usage for one invocation in the calling context."""
from contextlib import contextmanager
from contextvars import ContextVar
from math import ceil

_active = ContextVar('workbench_usage', default=None)
METRICS = ('input', 'output', 'read', 'write', 'cached_output', 'thought', 'rate_base')
TOTAL_FIELDS = {
    'input_tokens': 'input',
    'output_tokens': 'output',
    'cache_read_tokens': 'read',
    'cache_write_tokens': 'write',
    'thought_tokens': 'thought',
}


@contextmanager
def capture():
    sample = {}
    previous = _active.set(sample)
    try:
        yield sample
    finally:
        _active.reset(previous)


def reported_model(name):
    sample = _active.get()
    if sample is not None and isinstance(name, str) and name.strip():
        sample['model'] = name[:160]


def _is_count(value):
    return type(value) is int and 0 <= value < 2**53


def record(**counts):
    sample = _active.get()
    if sample is not None:
        sample.update({key: value for key, value in counts.items() if key in METRICS and _is_count(value)})


def has_counts():
    sample = _active.get()
    return sample is not None and any(_is_count(sample.get(key)) for key in ('input', 'output'))


def estimate_tokens(text):
    if not isinstance(text, str) or not text:
        return 0
    # Weights in hundredths of a token, including basic and supplementary Han.
    weight = 0
    for char in text:
        code = ord(char)
        if (0x3400 <= code <= 0x4DBF or 0x4E00 <= code <= 0x9FFF or 0xF900 <= code <= 0xFAFF
                or 0x20000 <= code <= 0x2FA1F or 0x30000 <= code <= 0x323AF):
            weight += 150
        else:
            weight += 2 if char.isspace() else 30
    return ceil(weight / 100)


def record_estimated_if_missing(input_text, output_text, thought_text=''):
    sample = _active.get()
    if sample is None or has_counts():
        return
    sample.update(input=estimate_tokens(input_text), output=estimate_tokens(output_text), estimated=True)
    if thought_text and 'thought' not in sample:
        sample['thought'] = estimate_tokens(thought_text)


def api_report(data):
    if not isinstance(data, dict):
        return
    reported_model(data.get('model'))
    usage = data.get('usage')
    if not isinstance(usage, dict):
        return
    inputs = usage.get('input_tokens_details') or usage.get('prompt_tokens_details') or {}
    outputs = usage.get('output_tokens_details') or usage.get('completion_tokens_details') or {}
    inputs = inputs if isinstance(inputs, dict) else {}
    outputs = outputs if isinstance(outputs, dict) else {}
    total = usage.get('input_tokens', usage.get('prompt_tokens'))
    hits = inputs.get('cached_tokens', usage.get('prompt_cache_hit_tokens'))
    misses = usage.get('prompt_cache_miss_tokens')
    if total is None and all(type(n) is int and n >= 0 for n in (hits, misses)):
        total = hits + misses
    record(input=total, rate_base=total, output=usage.get('output_tokens',usage.get('completion_tokens')),
           read=hits, write=inputs.get('cache_write_tokens', usage.get('cache_creation_input_tokens')),
           cached_output=outputs.get('cached_tokens'), thought=outputs.get('reasoning_tokens', usage.get('reasoning_tokens')))


def _first_count(usage, *keys):
    return next((usage[key] for key in keys if _is_count(usage.get(key))), None)


def acp_report(usage):
    if not isinstance(usage, dict):
        return
    sample = _active.get()
    if sample is None:
        return
    counts = {
        'input': _first_count(usage, 'inputTokens', 'input_tokens', 'promptTokens'),
        'output': _first_count(usage, 'outputTokens', 'output_tokens', 'completionTokens'),
        'read': _first_count(usage, 'cachedReadTokens', 'cached_read_tokens', 'cacheReadInputTokens'),
        'write': _first_count(usage, 'cachedWriteTokens', 'cached_write_tokens', 'cacheWriteInputTokens'),
        'thought': _first_count(usage, 'thoughtTokens', 'reasoningTokens'),
    }
    token_total = _first_count(usage, 'totalTokens', 'total_tokens')
    if not any(value is not None for value in counts.values()) and token_total is None:
        return
    previously_inclusive = 'rate_base' in sample and sample['rate_base'] == sample.get('input') and bool(sample.get('read'))
    record(**counts)
    inputs, outputs, read, write = (sample.get(key) for key in ('input', 'output', 'read', 'write'))
    if inputs is None or read is None:
        return
    if not any(counts[key] is not None for key in ('input', 'read')) and token_total is None:
        return
    inclusive = outputs is not None and token_total == inputs + outputs
    if token_total is None and counts['read'] is None and previously_inclusive:
        inclusive = True
    if read <= inputs and (inclusive or read == 0):
        record(rate_base=inputs)
    elif read > inputs and write and outputs is not None and token_total == inputs + outputs + read + write:
        # Retain the legacy sample shape for explicitly itemized cache writes.
        # The normalized summary can recover the separate-read denominator from these counts.
        sample.pop('rate_base', None)
    else:
        record(rate_base=inputs + read)


def _cache_ratio(rows, *, infer_separate_reads=False, scale=1):
    numerator = denominator = 0
    for row in rows:
        read, base = row.get('read'), row.get('rate_base')
        if not _is_count(read):
            return None
        inputs = row.get('input')
        if (infer_separate_reads and base is None and not row.get('estimated')
                and _is_count(inputs) and read > inputs):
            base = inputs + read
        if type(base) is not int or read > base:
            return None
        numerator += read
        denominator += base
    return scale * numerator / denominator if denominator else None


def _summarize_usage(rows):
    values = {}
    for key in METRICS[:-1]:
        reported = [r[key] for r in rows if _is_count(r.get(key))]
        if reported:
            values[key] = {'value': sum(reported), 'partial': len(reported) != len(rows)}
    totals = {name: values.get(key, {}).get('value') for name, key in TOTAL_FIELDS.items()}
    token_counts = [totals[key] for key in ('input_tokens', 'output_tokens') if totals[key] is not None]
    totals['total_tokens'] = sum(token_counts) if token_counts else None
    models = dict.fromkeys((row.get('role'), row['model']) for row in rows if 'model' in row)
    return {
        'calls': len(rows),
        'metrics': values,
        'hit_rate': _cache_ratio(rows, scale=100),
        'models': [{'role': role, 'model': model} for role, model in models],
        'totals': totals,
        'cache_hit_rate': _cache_ratio(rows, infer_separate_reads=True),
        'estimated': any(row.get('estimated') is True for row in rows),
    }


def summarize(rows):
    by_role = {}
    for row in rows:
        if row.get('role') is not None:
            by_role.setdefault(row['role'], []).append(row)
    summary = _summarize_usage(rows)
    summary['per_role'] = {role: _summarize_usage(samples) for role, samples in by_role.items()}
    return summary
