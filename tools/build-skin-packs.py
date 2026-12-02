#!/usr/bin/env python3
"""从客户端 WAD 生成「皮肤定义 → 0 号皮」的本地包。

原理：客户端每个皮肤的资源本来就在 DATA/FINAL 里，皮肤定义 data/characters/<c>/skins/skin<N>.bin
决定用哪些资源。把这个定义改写后塞进 skin0.bin 槽位，就能让基础皮肤加载该皮肤的全部资源
（模型、粒子、音效），不需要复制任何资源。

用法：
  python tools/build-skin-packs.py --champion Vayne --skins 11,2,44
  python tools/build-skin-packs.py --champion Vayne --all
"""
import argparse, json, os, shutil, struct, subprocess, sys, tempfile, zipfile
from compression import zstd

ROOT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
HASH_FILE = os.path.join(ROOT, 'LOL-GameAssistant', 'Tools', 'Cslol', 'hashes.game.txt')
MODTOOLS = os.path.join(ROOT, 'Tools', 'augment-hint-repro', 'bin', 'Debug',
                        'net11.0-windows10.0.19041.0', 'Tools', 'Cslol', 'mod-tools.exe')
RITOBIN = os.path.join(ROOT, 'Tools', 'augment-hint-repro', 'bin', 'Debug',
                       'net11.0-windows10.0.19041.0', 'Tools', 'Cslol', 'ritobin_cli.exe')
LOCAL_PACKS = os.path.join(os.environ['LOCALAPPDATA'], 'LOL-GameAssistant', 'Cslol', 'local-packs')
MANIFEST = os.path.join(os.environ['LOCALAPPDATA'], 'LOL-GameAssistant', 'FileSkinResources')

CHAR_DATA_TYPE = '0x9b67e9f6'   # SkinCharacterDataProperties
SKIN_ID_PROP = '0xa977f4ae'     # 皮肤 ID 字段


def fnv1a32(text):
    h = 0x811C9DC5
    for b in text.encode():
        h ^= b
        h = (h * 0x01000193) & 0xFFFFFFFF
    return h


def load_paths():
    table = {}
    with open(HASH_FILE, 'r', encoding='utf-8', errors='replace') as handle:
        for line in handle:
            h, _, path = line.partition(' ')
            if len(h) == 16:
                table[path.strip()] = int(h, 16)
    return table


def read_toc(path):
    with open(path, 'rb') as handle:
        head = handle.read(272)
        count = struct.unpack_from('<I', head, 268)[0]
        raw = handle.read(count * 32)
    entries = {}
    for i in range(count):
        e = raw[i * 32:(i + 1) * 32]
        h, off, csz, sz = struct.unpack_from('<QIII', e, 0)
        entries[h] = (off, csz, sz)
    return entries


def extract_chunk(wad_path, toc, digest):
    off, csz, sz = toc[digest]
    with open(wad_path, 'rb') as handle:
        handle.seek(off)
        return handle.read(csz), sz


def edit_bin(text, champion_dir, old_skin, new_skin):
    old_key = fnv1a32(f'characters/{champion_dir}/skins/skin{old_skin}')
    new_key = fnv1a32(f'characters/{champion_dir}/skins/skin{new_skin}')
    old_hex, new_hex = f'0x{old_key:08x}', f'0x{new_key:08x}'
    lines = text.splitlines(keepends=True)
    out, changed_key, removed_id = [], 0, 0
    for line in lines:
        if line.lstrip().startswith(f'{old_hex} = {CHAR_DATA_TYPE}'):
            line = line.replace(old_hex, new_hex, 1)
            changed_key += 1
        if f'link = {old_hex}' in line:
            line = line.replace(f'link = {old_hex}', f'link = {new_hex}')
        if line.strip().startswith(f'{SKIN_ID_PROP}: i32'):
            removed_id += 1
            continue
        out.append(line)
    return ''.join(out), changed_key, removed_id


def run(cmd, cwd=None):
    result = subprocess.run(cmd, cwd=cwd, capture_output=True, text=True, encoding='utf-8', errors='replace')
    if result.returncode != 0:
        raise RuntimeError('command failed: ' + ' '.join(cmd) + '\n' + (result.stderr or result.stdout))
    return result


def build_one(champion_key, wad_name, skin_num, skin_id, bin_hash, wad_path, toc, workdir):
    payload, raw_size = extract_chunk(wad_path, toc, bin_hash)
    src_bin = os.path.join(workdir, 'skin_src.bin')
    with open(src_bin, 'wb') as handle:
        handle.write(zstd.decompress(payload))

    src_txt = os.path.join(workdir, 'skin_src.txt')
    run([RITOBIN, src_bin, src_txt])
    text = open(src_txt, 'r', encoding='utf-8', errors='replace').read()

    edited, changed_key, removed_id = edit_bin(text, champion_key.lower(), skin_num, 0)
    if changed_key == 0:
        raise RuntimeError(f'skin{skin_num}: 没找到皮肤定义入口')

    edited_txt = os.path.join(workdir, 'skin_out.txt')
    open(edited_txt, 'w', encoding='utf-8').write(edited)
    out_bin = os.path.join(workdir, 'skin_out.bin')
    run([RITOBIN, edited_txt, out_bin])

    # 组装 raw 形式的 fantome，让 mod-tools 自己算哈希/压缩/校验
    project = os.path.join(workdir, 'project')
    shutil.rmtree(project, ignore_errors=True)
    os.makedirs(os.path.join(project, 'META'))
    rel = os.path.join('raw', 'data', 'characters', champion_key.lower(), 'skins', 'skin0.bin')
    os.makedirs(os.path.dirname(os.path.join(project, rel)))
    shutil.copyfile(out_bin, os.path.join(project, rel))
    json.dump({'Name': f'{champion_key} skin{skin_num}', 'Author': 'local', 'Version': '1.0'},
              open(os.path.join(project, 'META', 'info.json'), 'w', encoding='utf-8'))

    archive = os.path.join(workdir, 'pack.zip')
    if os.path.exists(archive):
        os.remove(archive)
    with zipfile.ZipFile(archive, 'w', zipfile.ZIP_DEFLATED) as zf:
        for base, _, files in os.walk(project):
            for name in files:
                full = os.path.join(base, name)
                zf.write(full, os.path.relpath(full, project))

    outdir = os.path.join(workdir, 'out')
    shutil.rmtree(outdir, ignore_errors=True)
    run([MODTOOLS, 'import', archive, outdir, '--game:' + GAME, '--noTFT'], cwd=os.path.dirname(MODTOOLS))

    produced = []
    for base, _, files in os.walk(outdir):
        produced += [os.path.join(base, n) for n in files if n.endswith('.wad.client')]
    if len(produced) != 1:
        raise RuntimeError(f'skin{skin_num}: 导入产物数量异常 {len(produced)}')
    target_dir = os.path.join(LOCAL_PACKS, wad_name, str(skin_id))
    os.makedirs(target_dir, exist_ok=True)
    target = os.path.join(target_dir, wad_name + '.wad.client')
    shutil.copyfile(produced[0], target)
    return target, os.path.getsize(target), changed_key, removed_id


def find_manifest():
    for base, _, files in os.walk(MANIFEST):
        if 'manifest.json' in files:
            return os.path.join(base, 'manifest.json')
    raise RuntimeError('找不到资源清单')


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument('--champion', required=True)
    parser.add_argument('--skins', default='')
    parser.add_argument('--all', action='store_true')
    parser.add_argument('--game', default=r'E:\WeGameApps\英雄联盟（含经典模式）\Game')
    global GAME
    GAME = parser.parse_args().game
    args = parser.parse_args()

    catalog = json.load(open(find_manifest(), 'r', encoding='utf-8'))
    entries = [e for e in catalog['files'] if e['championKey'].lower() == args.champion.lower()]
    if not entries:
        raise SystemExit('清单里没有这个英雄: ' + args.champion)
    wad_name = entries[0]['championKey']
    wad_path = os.path.join(GAME, 'DATA', 'FINAL', 'Champions', wad_name + '.wad.client')
    if not os.path.exists(wad_path):
        raise SystemExit('找不到 WAD: ' + wad_path)
    toc = read_toc(wad_path)
    paths = load_paths()

    wanted = set(int(x) for x in args.skins.split(',') if x.strip()) if args.skins else set()
    selected = [e for e in entries if args.all or int(e['skinNum']) in wanted]
    seen = set()
    print(f'{"皮肤":28} {"skinNum":>7} {"skinId":>9} {"包大小":>10}  结果')
    for entry in sorted(selected, key=lambda e: int(e['skinNum'])):
        skin_num = int(entry['skinNum'])
        key = (skin_num, entry['skinId'])
        if key in seen:
            continue          # 炫彩与本体共用同一份 bin
        seen.add(key)
        bin_path = f'data/characters/{args.champion.lower()}/skins/skin{skin_num}.bin'
        digest = paths.get(bin_path)
        if digest is None or digest not in toc:
            print(f'{entry["skinName"][:28]:28} {skin_num:>7} {entry["skinId"]:>9} {"-":>10}  跳过（客户端没有这个 bin）')
            continue
        workdir = tempfile.mkdtemp(prefix='skinpack-')
        try:
            target, size, keys, ids = build_one(wad_name, wad_name, skin_num, entry['skinId'], digest, wad_path, toc, workdir)
            print(f'{entry["skinName"][:28]:28} {skin_num:>7} {entry["skinId"]:>9} {size:>10,}  已写入 {target}')
        finally:
            shutil.rmtree(workdir, ignore_errors=True)
    print('完成')


if __name__ == '__main__':
    main()
