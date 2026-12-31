# SPDX-License-Identifier: AGPL-3.0-or-later
import hashlib
import os
from pathlib import Path
import tempfile
import unittest
from unittest.mock import patch

import shader_cache as cache


class ShaderCacheTests(unittest.TestCase):
    def setUp(self):
        tmp = tempfile.TemporaryDirectory()
        self.addCleanup(tmp.cleanup)
        self.addCleanup(os.chdir, Path.cwd())
        os.chdir(tmp.name)
        self.root = Path.cwd() / "cache"
        env = patch.dict(os.environ, XDG_CACHE_HOME=str(self.root), ULAC_SHADER_CACHE="1",
                         ULAC_SHADER_WORKERS="2")
        env.start()
        self.addCleanup(env.stop)
        target = patch.object(cache.sys, "platform", "linux")
        target.start()
        self.addCleanup(target.stop)
        Path("d3dcompiler_47.dll").write_bytes(b"test compiler")
        for i in range(3):
            Path(f"{i}.hlsl").write_text(f"job {i}")
        compiler = patch.object(cache, "compile_jobs", side_effect=self.compile)
        self.compiler = compiler.start()
        self.addCleanup(compiler.stop)

    @staticmethod
    def compile(jobs, workers):
        for job in jobs:
            for ext in cache.outputs(job):
                Path(f"{job}{ext}").write_text(Path(f"{job}.hlsl").read_text() + ext)

    def build(self, expected):
        for path in Path().iterdir():
            if path.suffix in cache.OUTPUTS or path.suffix in (".dxbc", ".geom"):
                path.unlink()
        self.compiler.reset_mock()
        cache.build(3)
        if expected:
            jobs, workers = self.compiler.call_args.args
            self.assertEqual(list(jobs), expected)
            self.assertEqual(workers, min(2, len(expected)))
        else:
            self.compiler.assert_not_called()
        for job in range(3):
            for ext in cache.outputs(job):
                self.assertEqual(Path(f"{job}{ext}").read_text(), Path(f"{job}.hlsl").read_text() + ext)

    def test_geometry_stage_roundtrip(self):
        self.build([0, 1, 2])
        Path("1.hlsl").write_text("// ULAC_GEOMETRY\njob 1")
        self.build([1])
        self.build([])
        self.assertTrue(Path("1.geom.dxbc").is_file())
        self.assertFalse(Path("0.geom").exists())

    def test_tessellation_stage_roundtrip(self):
        Path("1.hlsl").write_text("// ULAC_TESSELLATION\njob 1")
        Path("2.hlsl").write_text("// ULAC_GEOMETRY\n// ULAC_TESSELLATION\njob 2")
        self.build([0, 1, 2])
        self.build([])
        for job in (1, 2):
            for suffix in (".hull", ".hull.dxbc", ".domain", ".domain.dxbc"):
                self.assertTrue(Path(str(job) + suffix).is_file())
        self.assertFalse(Path("1.geom").exists())
        self.assertTrue(Path("2.geom.dxbc").is_file())

    def test_reorder_and_invalidation(self):
        self.build([0, 1, 2])
        Path("0.hlsl").write_text("job 2")
        Path("2.hlsl").write_text("job 0")
        self.build([])
        Path("1.hlsl").write_text("edited")
        self.build([1])
        for path in ["lil_common.hlsl", "Shaders/CGIncludes/UnityCG.cginc", "d3dcompiler_47.dll"]:
            file = Path(path)
            file.parent.mkdir(parents=True, exist_ok=True)
            file.write_text("first")
            self.build([0, 1, 2])
            file.write_text("changed")
            self.build([0, 1, 2])

    def test_corrupt_disabled_and_unwritable(self):
        self.build([0, 1, 2])
        entry = next(cache.cache_dir().iterdir())
        entry.write_bytes(b"broken")
        cache.build(3)
        self.assertEqual(len(self.compiler.call_args.args[0]), 1)
        self.build([])
        with patch.dict(os.environ, ULAC_SHADER_CACHE="0"):
            self.build([0, 1, 2])
        with patch.dict(os.environ, XDG_CACHE_HOME=str(Path("0.hlsl").absolute())):
            self.build([0, 1, 2])

    def test_failure_does_not_publish(self):
        self.compiler.side_effect = RuntimeError("failed")
        with self.assertRaises(RuntimeError):
            cache.build(3)
        self.assertFalse(cache.cache_dir().exists())

    def test_pinned_download_rechecked(self):
        path = Path("input")
        digest = hashlib.sha256(b"correct").hexdigest()
        with patch.object(cache.subprocess, "run", side_effect=lambda *a, **kw: path.write_bytes(b"correct")) as curl:
            cache.fetch_verified("fixture", digest, path)
            path.unlink()
            cache.fetch_verified("fixture", digest, path)
            self.assertEqual(path.read_bytes(), b"correct")
            curl.assert_called_once()
            (cache.cache_dir().parent / "inputs" / digest).write_bytes(b"wrong")
            cache.fetch_verified("fixture", digest, path)
            self.assertEqual(curl.call_count, 2)
            with self.assertRaises(ValueError):
                cache.fetch_verified("fixture", "0" * 64, path)

    def test_cache_roots(self):
        suffix = Path("Unilacrum/d3d11/v1")
        self.assertEqual(cache.cache_dir(), self.root / suffix)
        with patch.dict(os.environ, XDG_CACHE_HOME="relative"):
            self.assertEqual(cache.cache_dir(), Path.home() / ".cache" / suffix)
        with patch.object(cache.sys, "platform", "darwin"):
            self.assertEqual(cache.cache_dir(), Path.home() / "Library/Caches" / suffix)
        with patch.object(cache.sys, "platform", "win32"), patch.dict(os.environ, LOCALAPPDATA=str(self.root)):
            self.assertEqual(cache.cache_dir(), self.root / suffix)


if __name__ == "__main__":
    unittest.main()
