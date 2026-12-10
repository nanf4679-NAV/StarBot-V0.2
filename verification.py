"""Recognize the CLI's verification notice and open only Google's account challenge."""
from datetime import datetime
import json
from pathlib import Path
import re
from urllib.parse import parse_qs, urlsplit


NOTICE = 'Antigravity 需要验证 Google 账号。完成验证后，再向该成员发消息。'
HEADER = 'verification required'


def marker(text):
    return text.lstrip().removeprefix('⚠').lstrip('\ufe0f \t\r\n').strip().casefold()


def has_validation_reason(data):
    if isinstance(data,list):
        return any(has_validation_reason(item) for item in data)
    if isinstance(data,dict):
        if (data.get('@type')=='type.googleapis.com/google.rpc.ErrorInfo'
                and data.get('reason')=='VALIDATION_REQUIRED' and data.get('domain')=='cloudcode-pa.googleapis.com'):
            return True
        return any(has_validation_reason(data.get(key)) for key in ('error','details'))
    return False


def google_challenge(data):
    # Match the structured Google RPC error in the CLI log, never a URL in chat content.
    for match in reversed(list(re.finditer(r'\{\s*"@type"\s*:\s*"type\.googleapis\.com/google\.rpc\.ErrorInfo"', data))):
        try:
            error, _ = json.JSONDecoder().raw_decode(data, match.start())
            if not has_validation_reason(error):
                continue
            url = error['metadata']['validation_url']
            if not isinstance(url,str) or len(url)>8192 or re.search(r'[\x00-\x20\\\x7f]', url):
                continue
            parsed = urlsplit(url)
            if (parsed.scheme != 'https' or parsed.netloc != 'accounts.google.com'
                    or parsed.path != '/v3/signin/continue' or parsed.fragment):
                continue
            continuations = parse_qs(parsed.query,keep_blank_values=True).get('continue', [])
            if len(continuations) != 1:
                continue
            destination = urlsplit(continuations[0])
            if destination.scheme == 'https' and destination.netloc == 'developers.google.com':
                return url
        except (ValueError, KeyError, TypeError):
            continue
    return None


def challenge_for_turn(events, directory=None):
    directory = directory or Path.home()/'.gemini/antigravity-cli/log'
    for event in events:
        if event['phase'] != 'verification_required':
            continue
        stamp = datetime.fromisoformat(event['time']).timestamp()
        pid = event.get('acp_pid')
        pattern = f'acp-server-*-{pid}.log' if type(pid) is int else 'acp-server-*.log'
        # Earlier app versions only kept a timestamp with whole-second precision.
        candidates = [path for path in directory.glob(pattern) if abs(path.stat().st_mtime-stamp) <= (12 if pid else 2)]
        if len(candidates) != 1:
            continue
        with candidates[0].open('rb') as stream:
            stream.seek(max(0,candidates[0].stat().st_size-524288))
            url = google_challenge(stream.read().decode('utf-8', errors='replace'))
        if url:
            return url
    return None
