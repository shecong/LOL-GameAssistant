#!/usr/bin/env python3
"""给文件换肤包注入 SkinCharacterDataProperties 的技能特效绑定（0x87B1D303）。

背景
----
槽位 0 覆盖包里，皮肤定义是"原版 skin<N>.bin 改键"的副本。相机绑定类特效
（例如源计划薇恩 R 座舱 Vayne_Skin11_R_CameraBoundVFX）靠引擎按真实皮肤槽位
下发请求，槽位 0 不会触发；必须在定义里显式写一条绑定：

    0x87B1D303 list2[pointer] = { { spellObject, [effectNameHash] } }

PLskin 2.2.3 的 PROJECT Vayne 就是这么做的（99 字节属性块）。本工具把同一块
属性追加进指定背包的槽位 0 定义（vayne + jade_vayne 双份），再用 wad-make 重打包。

用法
----
    python tools/skin-effect-binding.py --pack <Vayne.wad.client> \
        --effect vayne_r_cameraboundvfx --spell 0xC80093C7 --out <new.wad.client>

    # 只给名字也行：--spell VayneInquisition 会去英雄根数据里查 SpellObject 哈希
    python tools/skin-effect-binding.py --pack <Vayne.wad.client> \
        --effect vayne_r_cameraboundvfx --spell VayneInquisition --game "C:\\Riot Games\\League of Legends\\Game"

依赖：FileSkinResources/<id>/Tools/Cslol 下的 wad-extract.exe / wad-make.exe / hashes.game.txt
"""
from __future__ import annotations

import argparse
import os
import shutil
import struct
import subprocess
import sys
import tempfile
import zlib
from pathlib import Path

BINDING_KEY = 0x87B1D303
SPELL_HASH_PROP = 0x1D369C29
HASH_PROP_BYTES = struct.pack("<I", SPELL_HASH_PROP)

# PLskin 2.2.3 里那条绑定的原始 99 字节（spell=0xC80093C7, effect=0xDD038753）。
# 两个哈希都是定宽 u32，运行期按模板里的已知字节定位后原地替换。
TEMPLATE_HEX = (
    "03d3b187818259000000010000007296ac674d0000000300b1c7c8438260"
    "00fb8a0b0000000100c9c66fa911c79300c8f8cde50901011d3c1f078183"
    "2300000001000000e443fa00170000000300f300039b11538703ddfeb343"
    "d50101864e2b990101"
)
TEMPLATE = bytes.fromhex(TEMPLATE_HEX)
TPL_SPELL = struct.pack("<I", 0xC80093C7)
TPL_EFFECT = struct.pack("<I", 0xDD038753)
TPL_SPELL_OFF = TEMPLATE.index(TPL_SPELL)
TPL_EFFECT_OFF = TEMPLATE.index(TPL_EFFECT)
TPL_TAIL = TEMPLATE[-4:]


def fnv1a32(text: str) -> int:
    value = 0x811C9DC5
    for byte in text.encode():
        value = ((value ^ byte) * 0x01000193) & 0xFFFFFFFF
    return value


def parse_prop(data: bytes) -> tuple[list[dict], int]:
    """解析 PROP v3：count + 类型表(count*u32) + 顺序条目 [size][key][payload]。"""
    if data[:4] != b"PROP":
        raise ValueError("不是 PROP 二进制")
    pos = 8
    links = struct.unpack_from("<i", data, pos)[0]
    pos += 4
    for _ in range(links):
        length = struct.unpack_from("<H", data, pos)[0]
        pos += 2 + length
    count = struct.unpack_from("<i", data, pos)[0]
    pos += 4 + 4 * count
    entries = []
    for _ in range(count):
        size = struct.unpack_from("<I", data, pos)[0]
        key = struct.unpack_from("<I", data, pos + 4)[0]
        entries.append({"size_off": pos, "size": size, "key": key, "data_off": pos + 8})
        pos += 4 + size
    if pos != len(data):
        raise ValueError(f"条目边界不一致：{pos} != {len(data)}")
    return entries, count


def has_binding(data: bytes) -> bool:
    return struct.pack("<I", BINDING_KEY) in data


def inject(path: Path, spell: int, effect: int) -> str:
    """把绑定属性插到第一个条目（SkinCharacterDataProperties）的最后一个 hash 属性之前。

    PROP v3 的条目布局是 [size][key][payload]，payload 开头是 u16 属性个数，后面是
    属性流；因此一次注入要同时改三处：插入字节、条目 size、属性计数。
    """
    data = bytearray(path.read_bytes())
    entries, _ = parse_prop(bytes(data))
    main = entries[0]
    block = bytearray(TEMPLATE)
    block[block.index(TPL_SPELL):block.index(TPL_SPELL) + 4] = struct.pack("<I", spell)
    block[block.index(TPL_EFFECT):block.index(TPL_EFFECT) + 4] = struct.pack("<I", effect)

    if has_binding(bytes(data)):
        # 已有绑定：定位属性块，原地改两个哈希（同宽替换，长度不变）。
        pos = data.index(struct.pack("<I", BINDING_KEY))
        if bytes(data[pos:pos + len(TEMPLATE)])[-4:] != TPL_TAIL:
            raise ValueError("已有绑定的布局与模板不一致，请先移除旧绑定再注入")
        data[pos + TPL_SPELL_OFF:pos + TPL_SPELL_OFF + 4] = struct.pack("<I", spell)
        data[pos + TPL_EFFECT_OFF:pos + TPL_EFFECT_OFF + 4] = struct.pack("<I", effect)
        path.write_bytes(bytes(data))
        return f"原地改写已有绑定（entry=0x{main['key']:08X}）"

    payload_start = main["data_off"]
    payload_end = main["size_off"] + 4 + main["size"]
    properties = struct.unpack_from("<H", data, payload_start)[0]
    anchor = bytes(data).find(HASH_PROP_BYTES, payload_start, payload_end)
    insert_at = anchor if anchor > payload_start else payload_end
    data[insert_at:insert_at] = block
    struct.pack_into("<I", data, main["size_off"], main["size"] + len(block))
    struct.pack_into("<H", data, payload_start, properties + 1)

    entries_after, _ = parse_prop(bytes(data))
    if len(entries_after) != len(entries) or [e["key"] for e in entries_after] != [e["key"] for e in entries]:
        raise ValueError("注入后条目结构发生变化")
    if entries_after[0]["size"] != main["size"] + len(block):
        raise ValueError("注入后条目 size 未正确增长")
    if struct.unpack_from("<H", data, payload_start)[0] != properties + 1:
        raise ValueError("注入后属性计数未正确增长")
    path.write_bytes(bytes(data))
    return (f"注入绑定 {len(block)} 字节（entry=0x{main['key']:08X}，"
            f"payload {main['size']}→{main['size'] + len(block)}，属性 {properties}→{properties + 1}）")


def find_tools() -> Path:
    root = Path(os.environ.get("LOCALAPPDATA", "")) / "LOL-GameAssistant" / "FileSkinResources"
    pointer = root / "current.txt"
    candidates = []
    if pointer.exists():
        candidates.append(root / pointer.read_text().strip() / "Tools" / "Cslol")
    if root.exists():
        candidates += [p / "Tools" / "Cslol" for p in sorted(root.iterdir(), key=lambda p: p.stat().st_mtime, reverse=True) if p.is_dir()]
    for candidate in candidates:
        if (candidate / "wad-extract.exe").exists() and (candidate / "wad-make.exe").exists():
            return candidate
    raise SystemExit("找不到 Tools/Cslol（wad-extract.exe / wad-make.exe）")


def run(exe: Path, *args: str, cwd: Path | None = None) -> None:
    result = subprocess.run([str(exe), *map(str, args)], cwd=str(cwd or exe.parent),
                            capture_output=True, text=True, encoding="utf-8", errors="replace")
    if result.returncode != 0:
        raise SystemExit(f"{exe.name} 失败（{result.returncode}）：{result.stderr or result.stdout}")


def resolve_spell(name: str, champion: str, game: Path, tools: Path, work: Path) -> int:
    """在英雄根数据里按名字找 SpellObject 哈希：名字串后面紧跟 0x1D369C29 hash 属性。"""
    wad = game / "DATA" / "FINAL" / "Champions" / f"{champion.capitalize()}.wad.client"
    if not wad.exists():
        raise SystemExit(f"找不到英雄 WAD：{wad}")
    out = work / "champ"
    out.mkdir(parents=True, exist_ok=True)
    run(tools / "wad-extract.exe", wad, out, tools / "hashes.game.txt")
    root_bin = out / "data" / "characters" / champion.lower() / f"{champion.lower()}.bin"
    if not root_bin.exists():
        raise SystemExit(f"找不到 {root_bin}")
    data = root_bin.read_bytes()
    needle = name.encode("ascii")
    at = data.find(needle)
    while at >= 0:
        tail = data[at + len(needle): at + len(needle) + 64]
        marker = struct.pack("<I", SPELL_HASH_PROP)
        hit = tail.find(marker)
        if hit >= 0:
            return struct.unpack_from("<I", tail, hit + 5)[0]
        at = data.find(needle, at + 1)
    raise SystemExit(f"没在 {root_bin.name} 里找到 {name} 的 SpellObject 哈希")


def main() -> int:
    parser = argparse.ArgumentParser(description="给换肤包注入技能特效绑定（0x87B1D303）")
    parser.add_argument("--pack", required=True, type=Path, help="skin0 覆盖包 Vayne.wad.client")
    parser.add_argument("--champion", default="vayne", help="英雄目录名，默认 vayne")
    parser.add_argument("--effect", required=True, help="特效名（如 vayne_r_cameraboundvfx）或 0x 哈希")
    parser.add_argument("--spell", required=True, help="SpellObject 哈希（0x...）或名字（如 VayneInquisition）")
    parser.add_argument("--game", type=Path, default=Path(r"C:\Riot Games\League of Legends\Game"))
    parser.add_argument("--out", type=Path, help="输出包路径，默认 <pack>.bound.wad.client")
    parser.add_argument("--no-jade", action="store_true", help="不处理 jade_<champion> 副本")
    parser.add_argument("--keep", action="store_true", help="保留解包目录")
    args = parser.parse_args()

    tools = find_tools()
    effect = int(args.effect, 16) if args.effect.lower().startswith("0x") else fnv1a32(args.effect.lower())
    work = Path(tempfile.mkdtemp(prefix="binding-"))
    try:
        if args.spell.lower().startswith("0x"):
            spell = int(args.spell, 16)
        else:
            spell = resolve_spell(args.spell, args.champion, args.game, tools, work)

        raw = work / "raw"
        raw.mkdir()
        run(tools / "wad-extract.exe", args.pack, raw, tools / "hashes.game.txt")

        targets = [raw / "data" / "characters" / args.champion / "skins" / "skin0.bin"]
        if not args.no_jade:
            jade = raw / "data" / "characters" / f"jade_{args.champion}" / "skins" / "skin0.bin"
            if jade.exists():
                targets.append(jade)

        print(f"包      : {args.pack}")
        print(f"spell   : 0x{spell:08X}")
        print(f"effect  : 0x{effect:08X}  ({args.effect})")
        for target in targets:
            if not target.exists():
                print(f"跳过（不存在）: {target.relative_to(raw)}")
                continue
            print(f"{target.relative_to(raw)}: {inject(target, spell, effect)}")

        out = args.out or args.pack.with_suffix(".bound.wad.client")
        run(tools / "wad-make.exe", raw, out)
        print(f"输出    : {out}  ({out.stat().st_size} 字节)")

        check = work / "check"
        check.mkdir()
        run(tools / "wad-extract.exe", out, check, tools / "hashes.game.txt")
        for target in targets:
            relative = target.relative_to(raw)
            produced = check / relative
            marker = "含绑定" if produced.exists() and has_binding(produced.read_bytes()) else "缺绑定"
            print(f"回读    : {relative} {marker}")
        return 0
    finally:
        if args.keep:
            print(f"保留解包目录: {work}")
        else:
            shutil.rmtree(work, ignore_errors=True)


if __name__ == "__main__":
    sys.exit(main())
