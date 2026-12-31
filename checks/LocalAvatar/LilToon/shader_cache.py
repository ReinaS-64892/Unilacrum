# SPDX-License-Identifier: AGPL-3.0-or-later
"""Cache all DXBC stages and their reflection reports for each staged shader job."""
import hashlib
import os
from pathlib import Path
import struct
import subprocess
import sys
import tempfile

OUTPUTS = (".vert", ".vert.dxbc", ".frag", ".frag.dxbc")
MAX_ENTRY = 32 << 20
COMPILER = Path(__file__).with_name("Compile.c")


def outputs(job):
    with Path(f"{job}.hlsl").open("rb") as source:
        stages = OUTPUTS
        marker = source.readline()
        if marker == b"// ULAC_GEOMETRY\n":
            stages += (".geom", ".geom.dxbc")
            marker = source.readline()
        if marker == b"// ULAC_TESSELLATION\n":
            stages += (".hull", ".hull.dxbc", ".domain", ".domain.dxbc")
        return stages


def cache_dir():
    if sys.platform == "win32":
        base = Path(os.environ.get("LOCALAPPDATA", ""))
        if not base.is_absolute():
            base = Path.home() / "AppData/Local"
    elif sys.platform == "darwin":
        base = Path.home() / "Library/Caches"
    else:
        base = Path(os.environ.get("XDG_CACHE_HOME", ""))
        if not base.is_absolute():
            base = Path.home() / ".cache"
    return base / "Unilacrum/d3d11/v1"


def fetch_verified(url, checksum, destination):
    """Reuse only the pinned archives normally downloaded by compile.sh."""
    path = None if os.environ.get("ULAC_SHADER_CACHE") == "0" else cache_dir().parent / "inputs" / checksum
    if path:
        try:
            data = path.read_bytes()
        except OSError:
            pass
        else:
            if hashlib.sha256(data).hexdigest() == checksum:
                destination.write_bytes(data)
                return
    subprocess.run(["curl", "-fsSL", "--retry", "2", url, "-o", destination], check=True)
    data = destination.read_bytes()
    if hashlib.sha256(data).hexdigest() != checksum:
        raise ValueError("Shader compiler dependency checksum mismatch")
    if path:
        try:
            publish(path, data)
        except OSError:
            print("Cannot cache shader compiler dependency.", file=sys.stderr)


def shared_key():
    # Include every file accessible to Compile.c's include handler, even
    # when referenced indirectly. Job numbers and absolute paths are transient.
    key = hashlib.sha256(b"Unilacrum D3D11 v1")
    files = [COMPILER, Path("d3dcompiler_47.dll"), *Path().glob("lil_*.hlsl")]
    for path in (Path("openlit_core.hlsl"), Path("VRC Light Volumes/LightVolumes.cginc"),
                 Path("VRC Light Volumes/LightVolumesBuildConfig.cginc")):
        if path.is_file():
            files.append(path)
    files.extend(sorted(p for p in Path("Shaders/CGIncludes").rglob("*") if p.is_file()))
    for path in sorted(files):
        name = path.name if path == COMPILER else path.as_posix()
        key.update(name.encode() + b"\0")
        key.update(hashlib.sha256(path.read_bytes()).digest())
    return key


def restore(path, job):
    try:
        with path.open("rb") as stream:
            entry = stream.read(MAX_ENTRY + 1)
    except OSError:
        return False
    files = outputs(job)
    lengths = struct.Struct(f"<{len(files)}I")
    body = entry[32:]
    if (len(entry) > MAX_ENTRY or len(body) < lengths.size or
            hashlib.sha256(path.name.encode() + body).digest() != entry[:32]):
        return False
    sizes = lengths.unpack_from(body)
    if not all(sizes) or sum(sizes) + lengths.size != len(body):
        return False
    offset = lengths.size
    for suffix, size in zip(files, sizes):
        Path(str(job) + suffix).write_bytes(body[offset:offset + size])
        offset += size
    return True


def store(path, job):
    parts = [Path(str(job) + suffix).read_bytes() for suffix in outputs(job)]
    lengths = struct.Struct(f"<{len(parts)}I")
    body = lengths.pack(*map(len, parts)) + b"".join(parts)
    if len(body) + 32 > MAX_ENTRY:
        return
    publish(path, hashlib.sha256(path.name.encode() + body).digest() + body)


def publish(path, data):
    # Readers see either the old complete entry or the new one.
    path.parent.mkdir(mode=0o700, parents=True, exist_ok=True)
    with tempfile.NamedTemporaryFile(dir=path.parent, delete=False) as out:
        temp = Path(out.name)
    try:
        temp.write_bytes(data)
        os.replace(temp, path)
    finally:
        temp.unlink(missing_ok=True)


def compile_jobs(jobs, workers):
    subprocess.run(["x86_64-w64-mingw32-gcc", "-std=c11", "-Wall", "-Wextra",
                    "-Wno-unused-parameter", "-O2", COMPILER, "-o", "compile.exe",
                    "-ld3dcompiler_47", "-ldxguid"], check=True)
    try:
        subprocess.run(["wine", "compile.exe", str(workers), *map(str, jobs)], check=True)
    finally:
        subprocess.run(["wineserver", "-w"], check=True)


def build(count):
    if not 1 <= count <= 1024:
        raise ValueError("Expected 1 to 1024 shader jobs")
    cpus = len(os.sched_getaffinity(0)) if hasattr(os, "sched_getaffinity") else os.cpu_count() or 1
    workers = int(os.environ.get("ULAC_SHADER_WORKERS", min(cpus, 8)))
    if not 1 <= workers <= 64:
        raise ValueError("ULAC_SHADER_WORKERS must be between 1 and 64")
    cache = None if os.environ.get("ULAC_SHADER_CACHE") == "0" else cache_dir()
    missing = {}
    if cache:
        key = shared_key()
    for job in range(count):
        path = None
        if cache:
            digest = key.copy()
            digest.update(Path(f"{job}.hlsl").read_bytes())
            path = cache / digest.hexdigest()
            if restore(path, job):
                continue
        missing[job] = path
    workers = min(workers, len(missing))
    print(f"D3D11: {count-len(missing)}/{count} cache hits, {len(missing)} to compile, "
          f"workers: {workers}", file=sys.stderr, flush=True)
    if missing:
        compile_jobs(missing, workers)
        for job, path in missing.items():
            if path:
                try:
                    store(path, job)
                except OSError:
                    print("Cannot write D3D11 cache. Continuing without caching.", file=sys.stderr)
                    break


if __name__ == "__main__":
    if sys.argv[1] == "--fetch":
        fetch_verified(sys.argv[2], sys.argv[3], Path(sys.argv[4]))
    else:
        build(int(sys.argv[1]))
