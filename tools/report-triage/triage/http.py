"""A small JSON-over-HTTPS client on the standard library, so the image needs no packages."""

import json
import time
import urllib.error
import urllib.request

USER_AGENT = "modderlords-report-triage"


class HttpError(Exception):
    def __init__(self, status, url, body):
        super().__init__(f"{status} from {url}: {body[:300]}")
        self.status = status
        self.body = body


def request(method, url, headers=None, body=None, timeout=60, retries=2):
    data = None
    all_headers = {"User-Agent": USER_AGENT, "Accept": "application/json", **(headers or {})}
    if body is not None:
        data = json.dumps(body).encode("utf-8")
        all_headers["Content-Type"] = "application/json"
    for attempt in range(retries + 1):
        req = urllib.request.Request(url, data=data, headers=all_headers, method=method)
        try:
            with urllib.request.urlopen(req, timeout=timeout) as res:
                raw = res.read().decode("utf-8")
                return json.loads(raw) if raw else None
        except urllib.error.HTTPError as e:
            text = e.read().decode("utf-8", "replace")
            if e.code >= 500 and attempt < retries:
                time.sleep(5 * (attempt + 1))
                continue
            raise HttpError(e.code, url, text) from None
        except urllib.error.URLError:
            if attempt < retries:
                time.sleep(5 * (attempt + 1))
                continue
            raise
    return None
