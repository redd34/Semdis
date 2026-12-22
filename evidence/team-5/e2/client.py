# A non-.NET client: the unmodified official OpenAI Python SDK. Only base_url and api_key differ from a direct call.
import json, sys, urllib.request
from openai import OpenAI

base, mode = sys.argv[1], sys.argv[2]
checks = []

def check(label, ok):
    checks.append(ok)
    print(f"  [{'ok' if ok else 'FAIL'}] {label}")

def ask(key, text, **extra):
    client = OpenAI(base_url=base + "/v1", api_key=key, max_retries=0)
    kwargs = dict(model="gpt-test", temperature=0, messages=[{"role": "user", "content": text}])
    kwargs.update(extra)
    raw = client.chat.completions.with_raw_response.create(**kwargs)
    done = raw.parse()
    if kwargs.get("stream"):
        answer = "".join(c.choices[0].delta.content or "" for c in done)
        outcome = "(streamed)"
    else:
        answer, outcome = done.choices[0].message.content, raw.headers["x-semdis"]
    print(f"  {key}: {text!r}{' ' + str(extra) if extra else ''}\n      -> {outcome}: {answer}")
    return outcome, answer

print(f"--- mode {mode}")
_, first = ask("sk-team-a", "How do I reset my password?")
o2, second = ask("sk-team-a", "Reset password how?")
if mode == "Observe":
    check("Observe never changes an answer: the reworded question reached the upstream", second != first)
    check("...but it is counted as a would-hit", o2 == "WouldHitSemantic")
else:
    check("Serve: a reworded question is answered from the cache", second == first and o2 == "ServedSemantic")
    o3, other = ask("sk-team-b", "How do I reset my password?")
    check("another tenant's key never sees that answer", other != first)
    _, streamed = ask("sk-team-a", "How do I reset my password?", stream=True)
    check("a streaming request gets the cached answer as SSE chunks", streamed == first)
    for extra in ({"tools": [{"type": "function", "function": {"name": "f", "parameters": {"type": "object"}}}]}, {"n": 2}, {"logprobs": True}):
        o, a = ask("sk-team-a", "How do I reset my password?", **extra)
        check(f"a field the gateway does not translate ({next(iter(extra))}) bypasses", a != first and o.startswith("Bypassed:"))
    try:
        ask("sk-wrong", "hello")
        check("unknown key is refused", False)
    except Exception as e:
        check("unknown key is refused with 401", getattr(e, "status_code", 0) == 401)

req = urllib.request.Request(base + "/stats", headers={"Authorization": "Bearer sk-team-a"})
print("  /stats for team-a:", urllib.request.urlopen(req).read().decode())
sys.exit(0 if all(checks) else 1)
