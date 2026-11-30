"""Command line: python -m scripter --url ws://HOST:7878/ws --token-file FILE [--no-llm]"""

from __future__ import annotations

import argparse
import asyncio
import logging
import os
import sys

from tvagent.connection import split_pin

from . import library
from .agent import Options, Scripter


def parse_args(argv: list[str] | None = None) -> argparse.Namespace:
    p = argparse.ArgumentParser(prog="scripter",
                                description="An AI agent that writes Lua object scripts on request in chat.")
    p.add_argument("--url", default=os.environ.get("TINYVERSE_URL", "ws://127.0.0.1:7878/ws"),
                   help="ws:// or wss:// URL of the world (default %(default)s, or TINYVERSE_URL); a wss:// "
                   "URL may end in #sha256=<hex> to accept exactly the certificate with that fingerprint")
    p.add_argument("--token", default=os.environ.get("TINYVERSE_TOKEN", ""),
                   help="agent token from `tinyverse-server token create` (or TINYVERSE_TOKEN)")
    p.add_argument("--token-file", help="file holding the token")
    p.add_argument("--name", default="", help="display name (default: the token's name, or Scripter)")
    p.add_argument("--ca-file", help="PEM certificate(s) to trust for a wss:// URL")
    p.add_argument("--password", default=os.environ.get("TINYVERSE_PASSWORD", ""),
                   help="the world's join password, when joining without a token")
    p.add_argument("--no-llm", action="store_true",
                   help="no model: attach the built-in example scripts by name, pair a button with a door; no API key needed")
    p.add_argument("--model", default=None, help="model id (default: SCRIPTER_MODEL or claude-opus-5-5; with --ollama: SCRIPTER_MODEL or OLLAMA_MODEL, required)")
    p.add_argument("--ollama", action="store_true",
                   help="use a local Ollama model in place of Claude: no API key, name the model with --model")
    p.add_argument("--ollama-url", default=os.environ.get("OLLAMA_URL", "http://127.0.0.1:11434"),
                   help="the Ollama server (default %(default)s, or OLLAMA_URL)")
    p.add_argument("--scripts-dir", default=None,
                   help="folder of example .lua scripts (default: SCRIPTER_SCRIPTS_DIR or the repository's scripts/lua)")
    p.add_argument("--reference", default=None,
                   help="the API document holding the Lua reference (default: SCRIPTER_REFERENCE or the "
                   "repository's docs/AGENT_API.md)")
    p.add_argument("--queue", type=int, default=3, help="requests that may wait (default %(default)s)")
    p.add_argument("--rate", type=int, default=3, help="requests per user per --rate-window (default %(default)s)")
    p.add_argument("--rate-window", type=float, default=120.0, help="seconds (default %(default)s)")
    p.add_argument("-v", "--verbose", action="store_true")
    return p.parse_args(argv)


def main(argv: list[str] | None = None) -> int:
    args = parse_args(argv)
    logging.basicConfig(level=logging.DEBUG if args.verbose else logging.INFO,
                        format="%(asctime)s %(levelname)s %(name)s: %(message)s", stream=sys.stderr)
    for noisy in ("websockets", "httpx", "anthropic"):
        logging.getLogger(noisy).setLevel(logging.WARNING)
    token = args.token
    if args.token_file:
        with open(args.token_file, encoding="utf-8") as f:
            token = f.read().strip()
    name = args.name or ("" if token else "Scripter")
    model = args.model
    if args.ollama and not args.no_llm:
        model = model or os.environ.get("SCRIPTER_MODEL") or os.environ.get("OLLAMA_MODEL")
        if not model:
            print("scripter: --ollama needs a model: --model NAME (see `ollama list`), or OLLAMA_MODEL", file=sys.stderr)
            return 2
    elif not args.no_llm and not os.environ.get("ANTHROPIC_API_KEY"):
        print("scripter: ANTHROPIC_API_KEY is not set; set it, or run with --ollama or --no-llm", file=sys.stderr)
        return 2
    if args.ca_file and not args.url.startswith("wss://"):
        print("scripter: --ca-file needs a wss:// URL", file=sys.stderr)
        return 2
    try:
        split_pin(args.url)
    except ValueError as e:
        print(f"scripter: --url: {e}", file=sys.stderr)
        return 2
    try:
        lib = library.load(args.scripts_dir, args.reference)
    except library.LibraryError as e:
        print(f"scripter: {e}", file=sys.stderr)
        return 2
    opts = Options(url=args.url, ca_file=args.ca_file, token=token, name=name, password=args.password,
                   no_llm=args.no_llm, model=model, ollama_url=args.ollama_url if args.ollama else None, queue_size=max(0, args.queue),
                   rate_requests=max(1, args.rate), rate_window=args.rate_window)
    return asyncio.run(Scripter(opts, lib).run())


if __name__ == "__main__":
    sys.exit(main())
