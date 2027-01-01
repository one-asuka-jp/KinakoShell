"""KinakoShell signed read client. Requires Python 3 and cryptography."""
import argparse
import base64
import hashlib
import http.client
import json
import os
from pathlib import Path
import re
import sys
from cryptography.hazmat.primitives import hashes, serialization as ser
from cryptography.hazmat.primitives.asymmetric import ec, utils


def public(key):
    return key.public_key().public_bytes(ser.Encoding.X962, ser.PublicFormat.UncompressedPoint)[1:]


def fingerprint(key):
    return hashlib.sha256(public(key)).hexdigest().upper()


def signed(key, session, nonce, path, label, message=None):
    method = "GET" if message is None else "POST"
    data = f"KinakoShell/2\n{session}\n{nonce}\n{method}\n{path}\n{label}".encode()
    if message is not None:
        data += b"\n" + message.encode()
    r, s = utils.decode_dss_signature(key.sign(data, ec.ECDSA(hashes.SHA256())))
    return {"X-Kinako-Viewer": label, "X-Kinako-Nonce": nonce,
            "X-Kinako-Key": base64.b64encode(public(key)).decode(),
            "X-Kinako-Signature": base64.b64encode(r.to_bytes(32, "big") + s.to_bytes(32, "big")).decode()}


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument("command", choices=["init", "id", "tail", "events", "chat"])
    parser.add_argument("--key", type=Path, default=Path.home() / ".kinako-viewer.pem")
    parser.add_argument("--host")
    parser.add_argument("--port", type=int, default=18743, help="Viewer HTTPS port (default 18743)")
    parser.add_argument("--label", default="viewer")
    parser.add_argument("--send", action="store_true", help="chat: send one line from stdin")
    parser.add_argument("--session", help="pin to a specific live session")
    args = parser.parse_args()
    if not 1 <= args.port <= 65535 or args.port in (18741, 18742):
        parser.error("Invalid viewer HTTPS port (18741 and 18742 are internal)")
    if args.command == "init":
        key = ec.generate_private_key(ec.SECP256R1())
        with os.fdopen(os.open(args.key, os.O_CREAT | os.O_EXCL | os.O_WRONLY, 0o600), "wb") as f:
            f.write(key.private_bytes(ser.Encoding.PEM, ser.PrivateFormat.PKCS8, ser.NoEncryption()))
    else:
        key = ser.load_pem_private_key(args.key.read_bytes(), password=None)
        if not isinstance(key, ec.EllipticCurvePrivateKey) or not isinstance(key.curve, ec.SECP256R1):
            parser.error("P-256 key required")
    print("SHA-256", fingerprint(key), file=sys.stderr)
    if args.command in ("init", "id"):
        return
    if not re.fullmatch(r"[A-Za-z0-9-]+\.[A-Za-z0-9-]+\.ts\.net", args.host or ""):
        parser.error("Specify --host device.tailnet.ts.net")
    if not re.fullmatch(r"[A-Za-z0-9_.-]{1,32}", args.label):
        parser.error("Invalid label")
    path = "/" + args.command
    if path == "/chat" and not args.session:
        parser.error("chat requires --session")
    if args.send and path != "/chat":
        parser.error("--send requires chat")
    message = input() if args.send else None
    conn = http.client.HTTPSConnection(args.host, args.port, timeout=15)
    conn.request("GET", "/challenge")
    res = conn.getresponse()
    if res.status != 200:
        sys.exit(f"Challenge HTTP {res.status}")
    challenge = json.load(res)
    session, nonce = challenge["session"], challenge["nonce"]
    if not re.fullmatch("[a-fA-F0-9]{64}", session):
        sys.exit("Invalid session")
    if not re.fullmatch("[A-F0-9]{64}", nonce):
        sys.exit("Invalid challenge")
    if args.session and session != args.session:
        sys.exit("Session changed")
    conn.request("POST" if args.send else "GET", path, body=message.encode() if args.send else None,
                 headers=signed(key, session, nonce, path, args.label, message))
    res = conn.getresponse()
    print("HTTP", res.status, res.getheader("X-Kinako-Viewer-Code", ""), file=sys.stderr)
    if args.send and res.status == 204:
        return
    if res.status != 200:
        sys.exit({202: "Registration or approval pending. Retry after approval.", 403: "Access denied", 423: "Output locked"}.get(res.status, "Request failed"))
    if path in ("/tail", "/chat"):
        print(json.dumps(json.load(res)))
    else:
        for line in res:
            if line.startswith(b"data: "):
                print(json.dumps(json.loads(line[6:])), flush=True)


if __name__ == "__main__":
    main()
