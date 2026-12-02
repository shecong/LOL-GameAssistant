#!/usr/bin/env python3
"""批量生成「皮肤定义 → 0 号皮」本地包（不解码，直接改入口键）。

每个皮肤一个包：local-packs/<英雄WAD名>/<皮肤ID>/<英雄WAD名>.wad.client
包里只有一条 skin0.bin 的 chunk，内容 = 客户端 skin<N>.bin 把入口键改成 skin0 的键。
客户端自己的资源（模型、粒子、音效）照常被引用，不需要复制。

用法:
  python tools/build-skin-packs-fast.py --champion Vayne
  python tools/build-skin-packs-fast.py --champion Vayne --skins 11,44
"""
import argparse, json, os, shutil, struct, subprocess, tempfile, zipfile
import threading, time
from compression import zstd

ROOT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
SCRIPT_DIR = os.path.dirname(os.path.abspath(__file__))


def find_tool(name):
    """从脚本位置向上找 Tools\\Cslol，兼容程序目录与仓库目录两种布局。"""
    candidates = []
    base = SCRIPT_DIR
    for _ in range(7):
        candidates.append(os.path.join(base, 'Tools', 'Cslol', name))
        candidates.append(os.path.join(base, 'LOL-GameAssistant', 'Tools', 'Cslol', name))
        base = os.path.dirname(base)
    candidates.append(os.path.join(ROOT, 'Tools', 'augment-hint-repro', 'bin', 'Debug',
                                   'net11.0-windows10.0.19041.0', 'Tools', 'Cslol', name))
    for candidate in candidates:
        if os.path.exists(candidate):
            return candidate
    return candidates[0]


HASH_FILE = find_tool('hashes.game.txt')
MODTOOLS = find_tool('mod-tools.exe')
LOCAL_PACKS = os.path.join(os.environ['LOCALAPPDATA'], 'LOL-GameAssistant', 'Cslol', 'local-packs')
RESOURCES = os.path.join(os.environ['LOCALAPPDATA'], 'LOL-GameAssistant', 'FileSkinResources')
OUTPUT_LOCK = threading.RLock()
PROGRESS = None


def log(message):
    with OUTPUT_LOCK:
        print(message, flush=True)


def planned_targets(champion, entries, args):
    wanted = {int(x) for x in args.skins.split(',') if x.strip()} if args.skins else None
    seen = set()
    for entry in sorted(entries, key=lambda e: (int(e['skinNum']), str(e['skinId']))):
        if wanted is not None and int(entry['skinNum']) not in wanted:
            continue
        skin_id = str(entry['skinId'])
        if skin_id not in seen:
            seen.add(skin_id)
            yield champion, 'skin', skin_id
    if not args.skip_chromas:
        for entry in entries:
            raw = str(entry.get('chromaId') or '')
            if not raw.isdigit() or int(raw) - int(entry.get('championId') or 0) * 1000 <= 0:
                continue
            skin_id = str(int(raw))
            if skin_id not in seen:
                seen.add(skin_id)
                yield champion, 'chroma', skin_id


class BuildProgress:
    def __init__(self, champions, catalog, args):
        self.pending = set()
        for champion in champions:
            entries = [e for e in catalog['files'] if e['championKey'] == champion]
            self.pending.update(planned_targets(champion, entries, args))
        self.state = {'stage': 'starting', 'champion': '', 'outputDirectory': os.path.abspath(LOCAL_PACKS),
                      'championsCompleted': 0, 'championsTotal': len(champions)}
        for kind in ('skin', 'chroma'):
            self.state[kind + 'Total'] = sum(item[1] == kind for item in self.pending)
            for outcome in ('Generated', 'Existing', 'Skipped', 'Failed'):
                self.state[kind + outcome] = 0
        self.last_emit = 0

    def emit(self, stage='running', force=False):
        with OUTPUT_LOCK:
            self.state['stage'] = stage
            now = time.monotonic()
            if force or now - self.last_emit >= .15:
                self.last_emit = now
                log('@@SKINPACK_PROGRESS@@' + json.dumps(self.state, ensure_ascii=False))

    def record(self, champion, kind, skin_id, outcome):
        with OUTPUT_LOCK:
            key = champion, kind, str(skin_id)
            if key not in self.pending:
                return
            self.pending.remove(key)
            self.state[kind + outcome] += 1
            self.state['champion'] = champion
            self.emit()

    def finish_champion(self, champion, failed=False):
        with OUTPUT_LOCK:
            for key in list(self.pending):
                if key[0] == champion:
                    self.record(*key, 'Failed' if failed else 'Skipped')
            self.state['championsCompleted'] += 1
            self.emit(force=True)


def report_target(champion, kind, skin_id, outcome):
    if PROGRESS is not None:
        PROGRESS.record(champion, kind, skin_id, outcome)


def read_game_path():
    settings = os.path.join(os.environ['LOCALAPPDATA'], 'LOL-GameAssistant', 'settings.json')
    try:
        with open(settings, 'r', encoding='utf-8', errors='replace') as handle:
            text = handle.read()
        marker = '"CslolGamePath"'
        index = text.find(marker)
        if index >= 0:
            start = text.find('"', index + len(marker) + 1)
            end = text.find('"', start + 1)
            if start >= 0 and end > start:
                return text[start + 1:end].replace('\\\\', '\\')
    except OSError:
        pass
    return ''


GAME = read_game_path()


def fnv1a32(text):
    h = 0x811C9DC5
    for b in text.encode():
        h ^= b
        h = (h * 0x01000193) & 0xFFFFFFFF
    return h


# 皮肤定义里有两个入口键：
#   key1 = characters/<英雄>/skins/skin<N>，指向角色数据（模型、粒子、音效引用）
#   key2 = 通过 0x62286e7e（link 属性）指向的 VFX/动画事件表
# 只改 key1 会得到「有模型、没特效」，两个都要换成 skin0.bin 里的值。
LINK_PROPERTY = 0x62286e7e


def find_key2(data):
    marker = struct.pack('<I', LINK_PROPERTY)
    index = data.find(marker)
    if index < 0 or index + 9 > len(data):
        return None
    return struct.unpack_from('<I', data, index + 5)[0]


def swap_keys(data, old1, new1, old2, new2):
    body = bytes(data)
    hits1 = body.count(struct.pack('<I', old1)) if old1 != new1 else 0
    if old1 != new1:
        body = body.replace(struct.pack('<I', old1), struct.pack('<I', new1))
    hits2 = body.count(struct.pack('<I', old2)) if old2 != new2 else 0
    if old2 != new2:
        body = body.replace(struct.pack('<I', old2), struct.pack('<I', new2))
    return body, hits1, hits2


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


def extract(wad, toc, digest):
    off, csz, _ = toc[digest]
    with open(wad, 'rb') as handle:
        handle.seek(off)
        return handle.read(csz)


def find_bin(paths, champion_key, skin_num):
    lower = champion_key.lower()
    direct = f'data/characters/{lower}/skins/skin{skin_num}.bin'
    if direct in paths:
        return direct
    suffix = f'/skins/skin{skin_num}.bin'
    for path in paths:
        if path.endswith(suffix) and path.startswith('data/characters/'):
            segment = path.split('/')[2]
            if segment.replace('_', '').lower() == lower.replace('_', '').lower():
                return path
    return None


def make_pack(bin_bytes, champion_key, workdir):
    project = os.path.join(workdir, 'project')
    shutil.rmtree(project, ignore_errors=True)
    os.makedirs(os.path.join(project, 'META'))
    rel = os.path.join('raw', 'data', 'characters', champion_key.lower(), 'skins', 'skin0.bin')
    os.makedirs(os.path.dirname(os.path.join(project, rel)))
    open(os.path.join(project, rel), 'wb').write(bin_bytes)
    json.dump({'Name': f'{champion_key} local', 'Author': 'local', 'Version': '1.0'},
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
    result = subprocess.run([MODTOOLS, 'import', archive, outdir, '--game:' + GAME, '--noTFT'],
                            cwd=os.path.dirname(MODTOOLS), capture_output=True, text=True)
    if result.returncode != 0:
        raise RuntimeError((result.stderr or result.stdout)[-400:])
    produced = [os.path.join(b, n) for b, _, fs in os.walk(outdir) for n in fs if n.endswith('.wad.client')]
    if len(produced) != 1:
        raise RuntimeError(f'导入产物数量异常 {len(produced)}')
    return produced[0]


def main():
    global GAME, PROGRESS
    parser = argparse.ArgumentParser()
    parser.add_argument('--champion', default='')
    parser.add_argument('--skins', default='')
    parser.add_argument('--all-champions', action='store_true')
    parser.add_argument('--skip-existing', action='store_true')
    parser.add_argument('--skip-chromas', action='store_true')
    parser.add_argument('--jobs', type=int, default=1)
    parser.add_argument('--game', default=GAME)
    args = parser.parse_args()
    GAME = args.game

    catalog = None
    for base, _, files in os.walk(RESOURCES):
        if 'manifest.json' in files:
            catalog = json.load(open(os.path.join(base, 'manifest.json'), 'r', encoding='utf-8'))
            break
    if catalog is None:
        raise SystemExit('找不到资源清单')

    entries = [e for e in catalog['files'] if e['championKey'].lower() == args.champion.lower()] if args.champion else []
    paths = load_paths()

    champions = sorted({e['championKey'] for e in catalog['files']}) if args.all_champions else \
                sorted({entries[0]['championKey']} if entries else [])
    if args.champion and not entries:
        raise SystemExit('清单里没有这个英雄')

    PROGRESS = BuildProgress(champions, catalog, args)
    PROGRESS.emit('starting', force=True)

    total_done = total_skipped = 0
    if args.jobs > 1 and len(champions) > 1:
        from concurrent.futures import ThreadPoolExecutor
        with ThreadPoolExecutor(max_workers=args.jobs) as pool:
            futures = []
            for index, champion in enumerate(champions, 1):
                champion_entries = [e for e in catalog['files'] if e['championKey'] == champion]
                futures.append(pool.submit(build_champion, champion, champion_entries, paths, args, index, len(champions)))
            for future in futures:
                try:
                    done, skipped = future.result()
                    total_done += done
                    total_skipped += skipped
                except Exception as error:
                    log(f'英雄生成失败：{error}')
    else:
        for index, champion in enumerate(champions, 1):
            champion_entries = [e for e in catalog['files'] if e['championKey'] == champion]
            done, skipped = build_champion(champion, champion_entries, paths, args, index, len(champions))
            total_done += done
            total_skipped += skipped
    PROGRESS.emit('completed', force=True)
    log(f'全部完成：生成 {total_done} 个，跳过 {total_skipped} 个')


def build_champion(wad_name, entries, paths, args, index, total):
    failed = False
    try:
        return build_champion_packs(wad_name, entries, paths, args, index, total)
    except Exception:
        failed = True
        raise
    finally:
        if PROGRESS is not None:
            PROGRESS.finish_champion(wad_name, failed)


def build_champion_packs(wad_name, entries, paths, args, index, total):
    wad = os.path.join(GAME, 'DATA', 'FINAL', 'Champions', wad_name + '.wad.client')
    if not os.path.exists(wad):
        log(f'[{index}/{total}] {wad_name}: 找不到 WAD，跳过')
        return 0, len(entries)
    try:
        toc = read_toc(wad)
    except Exception as error:
        log(f'[{index}/{total}] {wad_name}: WAD 读取失败 {error}，跳过')
        return 0, len(entries)

    base_bin_path = find_bin(paths, wad_name, 0)
    base_digest = paths.get(base_bin_path) if base_bin_path else None
    if base_digest is None or base_digest not in toc:
        log(f'[{index}/{total}] {wad_name}: 客户端缺少 skin0.bin，跳过')
        return 0, len(entries)
    base_data = zstd.decompress(extract(wad, toc, base_digest))
    base_key1 = fnv1a32(f'characters/{wad_name.lower()}/skins/skin0')
    base_key2 = find_key2(base_data)
    if base_key2 is None:
        log(f'[{index}/{total}] {wad_name}: skin0.bin 无 link 属性，跳过')
        return 0, len(entries)

    wanted = {int(x) for x in args.skins.split(',') if x.strip()} if args.skins else None
    done = skipped = 0
    seen_targets = set()
    for entry in sorted(entries, key=lambda e: (int(e['skinNum']), str(e['skinId']))):
        skin_num = int(entry['skinNum'])
        if wanted is not None and skin_num not in wanted:
            continue
        target_dir = os.path.join(LOCAL_PACKS, wad_name, str(entry['skinId']))
        target = os.path.join(target_dir, wad_name + '.wad.client')
        if target in seen_targets:
            continue
        seen_targets.add(target)
        if args.skip_existing and os.path.exists(target) and os.path.getsize(target) > 1024:
            skipped += 1
            report_target(wad_name, 'skin', entry['skinId'], 'Existing')
            continue
        bin_path = find_bin(paths, wad_name, skin_num)
        digest = paths.get(bin_path) if bin_path else None
        if digest is None or digest not in toc:
            skipped += 1
            report_target(wad_name, 'skin', entry['skinId'], 'Skipped')
            continue
        try:
            data = zstd.decompress(extract(wad, toc, digest))
        except Exception:
            skipped += 1
            report_target(wad_name, 'skin', entry['skinId'], 'Skipped')
            continue
        old_key = fnv1a32(f'characters/{wad_name.lower()}/skins/skin{skin_num}')
        old_key2 = find_key2(data)
        if old_key2 is None or data.count(struct.pack('<I', old_key)) == 0:
            skipped += 1
            report_target(wad_name, 'skin', entry['skinId'], 'Skipped')
            continue
        patched, hits1, hits2 = swap_keys(data, old_key, base_key1, old_key2, base_key2)
        workdir = tempfile.mkdtemp(prefix='skinpack-')
        try:
            pack = make_pack(patched, wad_name, workdir)
            os.makedirs(target_dir, exist_ok=True)
            shutil.copyfile(pack, target)
            done += 1
            report_target(wad_name, 'skin', entry['skinId'], 'Generated')
            log(f'[{index}/{total}] {wad_name:16} skin{skin_num:<3} id={entry["skinId"]:<7} {os.path.getsize(target):>8,} B  key1×{hits1} key2×{hits2}')
        except Exception as error:
            skipped += 1
            report_target(wad_name, 'skin', entry['skinId'], 'Failed')
            log(f'[{index}/{total}] {wad_name:16} skin{skin_num:<3} 生成失败：{error}')
        finally:
            shutil.rmtree(workdir, ignore_errors=True)
    if not args.skip_chromas:
        for entry in entries:
            raw_chroma = str(entry.get('chromaId') or '')
            if not raw_chroma.isdigit():
                continue                      # 变体条目没有独立皮肤号，走清单薄包
            chroma_id = int(raw_chroma)
            chroma_num = chroma_id - int(entry.get('championId') or 0) * 1000
            if chroma_num <= 0:
                continue
            target_dir = os.path.join(LOCAL_PACKS, wad_name, str(chroma_id))
            target = os.path.join(target_dir, wad_name + '.wad.client')
            if target in seen_targets:
                continue
            seen_targets.add(target)
            if args.skip_existing and os.path.exists(target) and os.path.getsize(target) > 1024:
                skipped += 1
                report_target(wad_name, 'chroma', chroma_id, 'Existing')
                continue
            bin_path = find_bin(paths, wad_name, chroma_num)
            digest = paths.get(bin_path) if bin_path else None
            if digest is None or digest not in toc:
                skipped += 1
                report_target(wad_name, 'chroma', chroma_id, 'Skipped')
                continue
            try:
                data = zstd.decompress(extract(wad, toc, digest))
            except Exception:
                skipped += 1
                report_target(wad_name, 'chroma', chroma_id, 'Skipped')
                continue
            old_key = fnv1a32(f'characters/{wad_name.lower()}/skins/skin{chroma_num}')
            old_key2 = find_key2(data)
            if old_key2 is None or data.count(struct.pack('<I', old_key)) == 0:
                skipped += 1
                report_target(wad_name, 'chroma', chroma_id, 'Skipped')
                continue
            patched, hits1, hits2 = swap_keys(data, old_key, base_key1, old_key2, base_key2)
            workdir = tempfile.mkdtemp(prefix='skinpack-')
            try:
                pack = make_pack(patched, wad_name, workdir)
                os.makedirs(target_dir, exist_ok=True)
                shutil.copyfile(pack, target)
                done += 1
                report_target(wad_name, 'chroma', chroma_id, 'Generated')
                log(f'[{index}/{total}] {wad_name:16} chroma{chroma_num:<3} id={chroma_id:<7} {os.path.getsize(target):>8,} B  key1×{hits1} key2×{hits2}')
            except Exception as error:
                skipped += 1
                report_target(wad_name, 'chroma', chroma_id, 'Failed')
                log(f'[{index}/{total}] {wad_name:16} chroma{chroma_num} 生成失败：{error}')
            finally:
                shutil.rmtree(workdir, ignore_errors=True)

    log(f'[{index}/{total}] {wad_name}: 生成 {done}，跳过 {skipped}')
    return done, skipped


if __name__ == '__main__':
    main()
