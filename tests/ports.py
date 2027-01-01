"""Offline tests. Never run tailscale or contact a receiver."""
import contextlib
import io
import json
from pathlib import Path
import sys
import tempfile
import unittest
from unittest.mock import patch

sys.path.insert(0, str(Path(__file__).resolve().parents[1]))
import setup_serve as serve
import viewer


class Ports(unittest.TestCase):
    def setUp(self):
        folder = tempfile.TemporaryDirectory()
        self.addCleanup(folder.cleanup)
        self.home = Path(folder.name)
        self.config = {"TCP": {"8443": {"HTTPS": True}},
                       "Web": {"example:8443": {"Handlers": {"/": {"Proxy": "http://127.0.0.1:3000"}}}}}
        self.original = json.dumps(self.config)
        self.writes = []

    def add(self, cmd, **kwargs):
        self.assertEqual(len(list(self.home.glob("kinako-serve-*.json"))), 1)
        port = cmd[3].split("=")[1]
        self.writes.append((port, cmd[4]))
        self.config["Web"]["example:" + port] = {"Handlers": {"/": {"Proxy": cmd[4]}}}

    def run_setup(self, *args, answer="YES", reads=None):
        with patch.object(sys,"argv",["setup",*args]), patch.object(Path,"home",return_value=self.home), \
             patch.object(serve.subprocess,"check_output",side_effect=reads or (lambda *a,**k: json.dumps(self.config))), \
             patch.object(serve.subprocess,"run",side_effect=self.add), patch("builtins.input",return_value=answer), \
             contextlib.redirect_stdout(io.StringIO()), contextlib.redirect_stderr(io.StringIO()):
            serve.main()

    def test_protect(self):
        for flag in ("--viewer","--publisher"):
            with self.assertRaises(ValueError):
                self.run_setup("ubuntu",flag,"8443","--apply")
        for args in [("--viewer","0"),("--publisher","65536"),("--viewer","18742"),("--viewer","18744")]:
            with self.assertRaises(SystemExit):
                self.run_setup("ubuntu","--apply",*args)
        self.run_setup("ubuntu")
        self.run_setup("ubuntu","--apply",answer="no")
        self.assertEqual(self.writes,[])

    def test_changed_or_unknown(self):
        for data in [[self.original,"{}"],["null"],["invalid"],['{"Unknown":{"18743":true}}'],
                     ['{"Foreground":{"a":{"Web":{"example:18743":{}}}}}']]:
            with self.assertRaises(ValueError):
                self.run_setup("ubuntu","--apply",reads=data)
        self.assertEqual(self.writes,[])

    def test_apply(self):
        self.run_setup("ubuntu","--apply")
        self.assertEqual(self.writes,[("18743","http://127.0.0.1:18741"),("18744","http://127.0.0.1:18742")])
        self.assertEqual(json.loads(next(self.home.glob("*.json")).read_text()),json.loads(self.original))
        with self.assertRaises(ValueError):
            self.run_setup("ubuntu","--apply")
        self.assertEqual(len(self.writes),2)

    def test_windows(self):
        self.run_setup("windows","--viewer","19743","--apply")
        self.assertEqual(self.writes,[("19743","http://127.0.0.1:18741")])

    def test_viewer(self):
        host = "pc.example.ts.net"
        with patch.object(Path,"home",return_value=self.home), contextlib.redirect_stderr(io.StringIO()):
            with patch.object(sys,"argv",["viewer","init"]):
                viewer.main()
            for command, port in [("tail",18743),("events",8443),("chat",19743)]:
                args = ["viewer", command, "--host",host,"--session","A"*64]
                if port != 18743:
                    args.extend(["--port",str(port)])
                with patch.object(sys,"argv",args), patch.object(viewer.http.client,"HTTPSConnection") as connect:
                    with self.assertRaises(SystemExit):
                        viewer.main()
                    connect.assert_called_once_with(host, port, timeout=15)


if __name__ == "__main__":
    unittest.main()
