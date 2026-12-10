"""Capture only explicit provider metering, scoped to one invocation on the calling thread."""
from contextlib import contextmanager
from contextvars import ContextVar

_active = ContextVar('workbench_usage', default=None)
METRICS = ('input', 'output', 'read', 'write', 'cached_output', 'rate_base')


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


def record(**counts):
    sample = _active.get()
    if sample is not None:
        sample.update({k:v for k,v in counts.items() if k in METRICS and type(v) is int and 0 <= v < 2**53})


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
           cached_output=outputs.get('cached_tokens'))


def acp_report(usage):
    if not isinstance(usage, dict):
        return
    inputs, outputs = usage.get('inputTokens'), usage.get('outputTokens')
    # Some ACP implementations count cache reads separately. Only use a confirmed inclusive denominator.
    inclusive = type(inputs) is int and type(outputs) is int and usage.get('totalTokens') == inputs + outputs
    record(input=inputs, output=outputs, read=usage.get('cachedReadTokens'),
           write=usage.get('cachedWriteTokens'), rate_base=inputs if inclusive else None)


def summarize(rows):
    values = {}
    for key in METRICS[:-1]:
        reported = [r[key] for r in rows if key in r]
        if reported:
            values[key] = {'value':sum(reported), 'partial':len(reported) != len(rows)}
    ratio = None
    if rows and all('read' in r and 'rate_base' in r and r['read'] <= r['rate_base'] for r in rows):
        denominator = sum(r['rate_base'] for r in rows)
        if denominator:
            ratio = 100 * sum(r['read'] for r in rows) / denominator
    return {'calls':len(rows), 'metrics':values, 'hit_rate':ratio,
            'models':list({(r['role'],r['model']):{'role':r['role'],'model':r['model']} for r in rows if 'model' in r}.values())}
