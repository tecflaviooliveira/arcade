"""Grava prévias silenciosas a partir das ROMs locais com MAME e FFmpeg."""

import argparse
from collections import OrderedDict
from concurrent.futures import ThreadPoolExecutor
from pathlib import Path
import re
import subprocess
import tempfile
import xml.etree.ElementTree as ET


ROOT = Path(__file__).resolve().parent.parent
MAME = ROOT / "mame64.exe"
OUTPUT = ROOT / "wheel" / "video"


def execute(program, *arguments):
    return subprocess.run(
        [str(program), *map(str, arguments)], cwd=ROOT,
        capture_output=True, encoding="utf-8", errors="replace",
    )


def available_games():
    ids = sorted({
        entry.stem if entry.is_file() else entry.name
        for entry in (ROOT / "roms").iterdir()
        if entry.is_dir() or entry.suffix.lower() in (".zip", ".7z")
    })
    ids = [name for name in ids if re.fullmatch(r"[a-z0-9_]+", name)]
    games = OrderedDict()
    for start in range(0, len(ids), 100):
        group = ids[start:start + 100]
        audit = execute(MAME, "-verifyroms", *group).stdout
        good = set(re.findall(
            r"^romset (\w+)(?: \[[^\]]+\])? is (?:good|best available)\s*$",
            audit, re.MULTILINE,
        ))
        listing = execute(MAME, "-listxml", *group)
        if not listing.stdout.strip():
            continue
        for machine in ET.fromstring(listing.stdout).findall("machine"):
            name = machine.get("name")
            if name not in good or name not in group or machine.get("runnable") == "no":
                continue
            display = machine.find("display")
            games[name] = int(display.get("rotate", 0)) if display is not None else 0
    return games


def record(game, rotation, ffmpeg, seconds, destination, play=False, warmup=0):
    destination.mkdir(parents=True, exist_ok=True)
    with tempfile.TemporaryDirectory(prefix=f"wheel-{game}-") as work:
        work = Path(work)
        temporary_video = work / "capture.avi"
        automation = [
            "-autoboot_delay", "0", "-autoboot_script", ROOT / "wheel" / "demonstracao.lua",
        ] if play else []
        common_options = (
            MAME, game, "-noreadconfig", "-video", "none", "-sound", "none",
            "-skip_gameinfo", "-nothrottle", "-nocheat", "-noplugins", "-noautosave",
            "-cfg_directory", work / "cfg", "-nvram_directory", work / "nvram",
            "-diff_directory", work / "diff", "-state_directory", work / "state",
        )
        if warmup:
            result = execute(*common_options, "-seconds_to_run", warmup, "-frameskip", 11)
            if result.returncode:
                raise RuntimeError((result.stderr or result.stdout).strip())
        result = execute(
            *common_options, "-seconds_to_run", seconds, "-aviwrite", temporary_video,
            "-snapsize", "240x320" if rotation in (90, 270) else "320x240", *automation,
        )
        if result.returncode or not temporary_video.is_file():
            raise RuntimeError((result.stderr or result.stdout).strip())

        encoded = work / "preview.mp4"
        result = execute(
            ffmpeg, "-hide_banner", "-loglevel", "error", "-i", temporary_video,
            "-vf", "fps=30,setsar=1",
            "-an", "-c:v", "libx264", "-preset", "veryfast", "-crf", 19,
            "-threads", 2, "-pix_fmt", "yuv420p", "-movflags", "+faststart", encoded,
        )
        if result.returncode:
            raise RuntimeError(result.stderr.strip())
        return encoded.read_bytes()


def trim(game, ffmpeg, source, start, duration, destination):
    video = destination / f"{game}.mp4"
    poster = destination / f"{game}.jpg"
    with tempfile.TemporaryDirectory(prefix=f"wheel-media-{game}-") as work:
        encoded = Path(work) / video.name
        image = Path(work) / poster.name
        result = execute(
            ffmpeg, "-hide_banner", "-loglevel", "error", "-ss", start, "-i", source,
            "-t", duration, "-an", "-c:v", "libx264", "-preset", "veryfast", "-crf", 19,
            "-threads", 2, "-pix_fmt", "yuv420p", "-movflags", "+faststart", encoded,
        )
        if result.returncode or not encoded.is_file():
            raise RuntimeError(result.stderr.strip())
        result = execute(
            ffmpeg, "-hide_banner", "-loglevel", "error", "-ss", 1, "-i", encoded,
            "-frames:v", 1, "-q:v", 2, image,
        )
        if result.returncode or not image.is_file():
            raise RuntimeError(result.stderr.strip())
        video.write_bytes(encoded.read_bytes())
        poster.write_bytes(image.read_bytes())


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("jogos", nargs="*", help="IDs das ROMs. O padrão inclui todos os jogos disponíveis.")
    parser.add_argument("--ffmpeg", default="ffmpeg", help="Executável FFmpeg com libx264.")
    parser.add_argument("--inicio", type=int, default=30, help="Segundo em que começa o trecho.")
    parser.add_argument("--duracao", type=int, default=10, help="Duração da prévia em segundos.")
    parser.add_argument("--jogar", action="store_true", help="Insere créditos e envia comandos para a gravação.")
    parser.add_argument("--aquecimento", type=int, default=0, help="Segundos para preparar a NVRAM temporária antes de gravar.")
    parser.add_argument("--brutos", type=Path, help="Pasta opcional para guardar somente as gravações completas.")
    options = parser.parse_args()
    if options.inicio < 0 or options.duracao < 2 or options.aquecimento < 0:
        parser.error("Use início e aquecimento a partir de zero e duração de pelo menos 2 segundos.")
    games = available_games()
    unknown = set(options.jogos) - games.keys()
    if unknown:
        parser.error("ROMs indisponíveis: " + ", ".join(sorted(unknown)))

    def create(game):
        try:
            if options.brutos:
                encoded = record(game, games[game], options.ffmpeg, options.inicio + options.duracao,
                                 options.brutos, options.jogar, options.aquecimento)
                (options.brutos / (game + ".mp4")).write_bytes(encoded)
            else:
                with tempfile.TemporaryDirectory(prefix="wheel-source-") as folder:
                    source = Path(folder) / "capture.mp4"
                    source.write_bytes(record(game, games[game], options.ffmpeg, options.inicio + options.duracao + 1,
                                              OUTPUT, options.jogar, options.aquecimento))
                    trim(game, options.ffmpeg, source, options.inicio, options.duracao, OUTPUT)
            print(f"{game}: OK", flush=True)
            return True
        except (OSError, RuntimeError) as error:
            print(f"{game}: {error}", flush=True)
            return False

    with ThreadPoolExecutor(max_workers=3) as executor:
        return 0 if all(list(executor.map(create, options.jogos or games))) else 1


if __name__ == "__main__":
    raise SystemExit(main())
