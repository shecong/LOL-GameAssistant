#!/usr/bin/env node
// 将 PLskin 2.2.4 的 v2 皮肤包（blocks + brotli + AES-256-GCM）无损转为本项目
// SkinPackageStore 使用的 v1 skins.plskin（逐条目 AES-256-GCM，明文为 .fantome ZIP）。
//
// 用法：
//   node tools/convert-plskin-v2.mjs --input <PLskin resources/GameSkins 目录> --output <输出目录>
// 输出目录会生成 skins.plskin 与 manifest.json。
//
// 转换逻辑（已用 PLskin 2.2.4 的 skins/Annie/Goth Annie.fantome 与 v1 目标逐字节比对验证）：
//   - v2 block 明文 = AES-256-GCM 解密 -> brotli 解压；
//   - block 内 extras（META/info.json）与 wads.chunks 的原始数据拼回 .fantome ZIP：
//       WAD 头 "RW" 3 3、TOC 按 hash 数值升序、flags=0、checksum=sha256(chunk) 前 8 字节；
//       ZIP 条目顺序 META/info.json -> WAD/<name>，deflate level 6，UTF-8 flag，时间/属性清零；
//   - 重建的每条 .fantome 校验 size 与 manifest.sha256，再用项目默认 key 加密为 v1 条目。

import fs from 'node:fs';
import path from 'node:path';
import crypto from 'node:crypto';
import zlib from 'node:zlib';

const DEFAULT_KEY = 'mRPqttejVfINzIh0r5KRoteQqgVma/tdJFG+IwugAnM=';
const DEFAULT_NONCE_NOTE = 'v1 nonce: 12 random bytes, base64';

function parseArgs(argv) {
  const out = {};
  for (let i = 0; i < argv.length; i++) {
    if (argv[i] === '--input') out.input = argv[++i];
    else if (argv[i] === '--output') out.output = argv[++i];
    else if (argv[i] === '--key') out.key = argv[++i];
    else if (argv[i] === '--help' || argv[i] === '-h') out.help = true;
    else throw new Error('未知参数: ' + argv[i]);
  }
  return out;
}

let crcTable = null;
function crc32(buf) {
  if (typeof zlib.crc32 === 'function') return zlib.crc32(buf) >>> 0;
  if (!crcTable) {
    crcTable = new Uint32Array(256);
    for (let n = 0; n < 256; n++) {
      let c = n;
      for (let k = 0; k < 8; k++) c = (c & 1) ? (0xedb88320 ^ (c >>> 1)) : (c >>> 1);
      crcTable[n] = c >>> 0;
    }
  }
  let c = 0xffffffff;
  for (let i = 0; i < buf.length; i++) c = crcTable[(c ^ buf[i]) & 0xff] ^ (c >>> 8);
  return (c ^ 0xffffffff) >>> 0;
}

function sha256(buf) { return crypto.createHash('sha256').update(buf).digest(); }

function buildWad(raw, file) {
  if (!Array.isArray(file.wads) || file.wads.length !== 1) throw new Error('仅支持单 WAD 条目: ' + file.fileName);
  const w = file.wads[0];
  const chunks = w.chunks.map((c) => {
    if (!Array.isArray(c) || c.length !== 3) throw new Error('chunk 字段异常: ' + file.fileName);
    const hash = BigInt('0x' + c[0]);
    const offset = Number(c[1]), size = Number(c[2]);
    if (offset < 0 || size < 0 || offset + size > raw.length) throw new Error('chunk 越界: ' + file.fileName);
    return { hash, offset, size, data: raw.subarray(offset, offset + size) };
  }).sort((a, b) => (a.hash < b.hash ? -1 : a.hash > b.hash ? 1 : 0));
  const n = chunks.length;
  const header = Buffer.alloc(272);
  header.write('RW', 0, 'ascii'); header[2] = 3; header[3] = 3;
  header.writeUInt32LE(n, 268);
  const toc = Buffer.alloc(n * 32);
  let offset = 272 + n * 32;
  for (let i = 0; i < n; i++) {
    const c = chunks[i], e = i * 32;
    toc.writeBigUInt64LE(c.hash, e);
    toc.writeUInt32LE(offset, e + 8);
    toc.writeUInt32LE(c.size, e + 12);
    toc.writeUInt32LE(c.size, e + 16);
    toc.writeUInt32LE(0, e + 20);
    sha256(c.data).copy(toc, e + 24, 0, 8);
    offset += c.size;
  }
  return Buffer.concat([header, toc, ...chunks.map((c) => c.data)]);
}

function makeZip(entries) {
  const localParts = [], centralParts = [];
  let offset = 0;
  for (const ent of entries) {
    const name = Buffer.from(ent.name, 'utf8');
    const comp = zlib.deflateRawSync(ent.data, { level: 6 });
    const crc = crc32(ent.data);
    const lh = Buffer.alloc(30);
    lh.writeUInt32LE(0x04034b50, 0); lh.writeUInt16LE(20, 4); lh.writeUInt16LE(0x0800, 6);
    lh.writeUInt16LE(8, 8); lh.writeUInt16LE(0, 10); lh.writeUInt16LE(0, 12);
    lh.writeUInt32LE(crc, 14); lh.writeUInt32LE(comp.length, 18); lh.writeUInt32LE(ent.data.length, 22);
    lh.writeUInt16LE(name.length, 26); lh.writeUInt16LE(0, 28);
    localParts.push(lh, name, comp);

    const ch = Buffer.alloc(46);
    ch.writeUInt32LE(0x02014b50, 0); ch.writeUInt16LE(20, 4); ch.writeUInt16LE(20, 6);
    ch.writeUInt16LE(0x0800, 8); ch.writeUInt16LE(8, 10); ch.writeUInt16LE(0, 12); ch.writeUInt16LE(0, 14);
    ch.writeUInt32LE(crc, 16); ch.writeUInt32LE(comp.length, 20); ch.writeUInt32LE(ent.data.length, 24);
    ch.writeUInt16LE(name.length, 28);
    ch.writeUInt32LE(0, 38); // external attrs
    ch.writeUInt32LE(offset, 42);
    centralParts.push(ch, name);
    offset += lh.length + name.length + comp.length;
  }
  const central = Buffer.concat(centralParts);
  const eocd = Buffer.alloc(22);
  eocd.writeUInt32LE(0x06054b50, 0);
  eocd.writeUInt16LE(entries.length, 8); eocd.writeUInt16LE(entries.length, 10);
  eocd.writeUInt32LE(central.length, 12); eocd.writeUInt32LE(offset, 16);
  return Buffer.concat([...localParts, central, eocd]);
}

function rebuildFantome(raw, file) {
  const entries = [];
  for (const ex of file.extras || []) {
    const [name, off, size] = ex;
    if (typeof name !== 'string' || off < 0 || size < 0 || off + size > raw.length) throw new Error('extra 越界: ' + file.fileName);
    entries.push({ name, data: Buffer.from(raw.subarray(off, off + size)) });
  }
  for (const w of file.wads || []) {
    const wadName = String(w.name).replace(/^WAD\//, '');
    entries.push({ name: 'WAD/' + wadName, data: buildWad(raw, file) });
  }
  entries.sort((a, b) => (a.name === 'META/info.json' ? -1 : b.name === 'META/info.json' ? 1 : 0));
  return makeZip(entries);
}

function convert(inputDir, outputDir, keyBase64) {
  const source = path.resolve(inputDir);
  const skinsPath = fs.existsSync(path.join(source, 'skins.plskin')) ? path.join(source, 'skins.plskin') : path.join(source, 'GameSkins', 'skins.plskin');
  const manifestPath = fs.existsSync(path.join(source, 'manifest.json')) ? path.join(source, 'manifest.json') : path.join(source, 'GameSkins', 'manifest.json');
  if (!fs.existsSync(skinsPath)) throw new Error('找不到 skins.plskin: ' + skinsPath);
  if (!fs.existsSync(manifestPath)) throw new Error('找不到 manifest.json: ' + manifestPath);
  const pkg = fs.readFileSync(skinsPath);
  if (pkg.toString('ascii', 0, 8) !== 'PLSKINPK') throw new Error('皮肤包 magic 不是 PLSKINPK');
  const dataLen = pkg.readUInt32LE(8);
  const header = JSON.parse(pkg.toString('utf8', 12 + dataLen));
  if (header.version !== 2 || !Array.isArray(header.blocks) || !Array.isArray(header.files)) {
    throw new Error(`输入不是受支持的 PLskin v2 格式（version=${header.version}）`);
  }
  if (header.algorithm !== 'aes-256-gcm') throw new Error('不支持的加密算法: ' + header.algorithm);
  const manifest = JSON.parse(fs.readFileSync(manifestPath, 'utf8'));
  if (!Array.isArray(manifest.files) || manifest.files.length !== header.files.length) {
    throw new Error('manifest.json 与 skins.plskin 条目数不一致');
  }
  const key = Buffer.from(keyBase64 || DEFAULT_KEY, 'base64');
  if (key.length !== 32) throw new Error('packageKey 必须是 32 字节 base64');
  const manifestByName = new Map(manifest.files.map((f) => [f.fileName, f]));
  const headerByName = new Map(header.files.map((f) => [f.fileName, f]));
  if (manifestByName.size !== manifest.files.length || headerByName.size !== header.files.length) throw new Error('条目文件名重复');

  fs.mkdirSync(outputDir, { recursive: true });
  const tempOut = path.join(outputDir, 'skins.plskin.tmp');
  const finalOut = path.join(outputDir, 'skins.plskin');
  const fd = fs.openSync(tempOut, 'w');
  const prefix12 = Buffer.alloc(12);
  prefix12.write('PLSKINPK', 0, 'ascii');
  fs.writeSync(fd, prefix12, 0, 12, 0);
  let dataOffset = 0;

  const filesByBlock = new Map();
  for (const f of header.files) {
    if (!filesByBlock.has(f.block)) filesByBlock.set(f.block, []);
    filesByBlock.get(f.block).push(f);
  }
  const metaByName = new Map();
  let done = 0;
  const startedAt = Date.now();
  try {
    for (let bi = 0; bi < header.blocks.length; bi++) {
      const block = header.blocks[bi];
      const files = filesByBlock.get(bi) || [];
      if (files.length === 0) continue;
      const nonce = Buffer.from(block.nonce, 'base64url');
      const tag = Buffer.from(block.tag, 'base64');
      const cipher = pkg.subarray(12 + block.offset, 12 + block.offset + block.encryptedSize);
      const decipher = crypto.createDecipheriv('aes-256-gcm', key, nonce);
      decipher.setAuthTag(tag);
      const compressed = Buffer.concat([decipher.update(cipher), decipher.final()]);
      const raw = zlib.brotliDecompressSync(compressed);
      if (raw.length !== block.rawSize) throw new Error(`block ${bi} 解压长度不符: ${raw.length} != ${block.rawSize}`);

      for (const hf of files) {
        const mf = manifestByName.get(hf.fileName);
        if (!mf) throw new Error('manifest 缺少条目: ' + hf.fileName);
        if (hf.sha256.toLowerCase() !== mf.sha256.toLowerCase() || hf.size !== mf.size) throw new Error('manifest 与包内元数据不一致: ' + hf.fileName);
        const fantome = rebuildFantome(raw, hf);
        const digest = sha256(fantome).toString('hex');
        if (fantome.length !== mf.size || digest !== mf.sha256.toLowerCase()) {
          throw new Error(`重建校验失败 ${hf.fileName}: size=${fantome.length}/${mf.size} sha=${digest}/${mf.sha256}`);
        }
        const n = crypto.randomBytes(12);
        const cipher2 = crypto.createCipheriv('aes-256-gcm', key, n);
        const enc = Buffer.concat([cipher2.update(fantome), cipher2.final()]);
        const t = cipher2.getAuthTag();
        fs.writeSync(fd, enc, 0, enc.length, 12 + dataOffset);
        metaByName.set(hf.fileName, {
          fileName: hf.fileName, offset: dataOffset, size: enc.length, encryptedSize: enc.length,
          nonce: n.toString('base64'), tag: t.toString('base64')
        });
        dataOffset += enc.length;
        done++;
        if (done % 500 === 0) {
          const el = ((Date.now() - startedAt) / 1000).toFixed(1);
          process.stderr.write(`[convert] ${done}/${header.files.length} 条，已写入 ${(dataOffset / 1048576).toFixed(1)} MB，耗时 ${el}s\n`);
        }
      }
      if (bi % 200 === 0) {
        // 释放大 block 引用
      }
    }
    if (metaByName.size !== manifest.files.length) throw new Error('转换条目数不完整');
    const ordered = manifest.files.map((f) => metaByName.get(f.fileName));
    if (ordered.some((x) => !x)) throw new Error('缺失输出条目');
    const outHeader = { version: 1, patch: manifest.patch || '', files: ordered };
    const json = Buffer.from(JSON.stringify(outHeader), 'utf8');
    fs.writeSync(fd, json, 0, json.length, 12 + dataOffset);
    const lenBuf = Buffer.alloc(4); lenBuf.writeUInt32LE(dataOffset, 0);
    fs.writeSync(fd, lenBuf, 0, 4, 8);
    fs.fsyncSync(fd);
    fs.closeSync(fd);
    fs.renameSync(tempOut, finalOut);
    fs.copyFileSync(manifestPath, path.join(outputDir, 'manifest.json'));
    return {
      entries: ordered.length, blocks: header.blocks.length, patch: manifest.patch || '',
      dataLength: dataOffset, packageSize: 12 + dataOffset + json.length,
      sha256: crypto.createHash('sha256').update(fs.readFileSync(finalOut)).digest('hex')
    };
  } catch (err) {
    try { fs.closeSync(fd); } catch (_) {}
    try { fs.unlinkSync(tempOut); } catch (_) {}
    throw err;
  }
}

const args = parseArgs(process.argv.slice(2));
if (args.help || !args.input || !args.output) {
  console.log('用法: node tools/convert-plskin-v2.mjs --input <PLskin resources/GameSkins> --output <输出目录> [--key <base64>]');
  process.exit(args.help ? 0 : 1);
}
try {
  const stats = convert(args.input, args.output, args.key);
  console.log(JSON.stringify(stats, null, 2));
} catch (e) {
  console.error('[convert] 失败: ' + e.message);
  process.exit(1);
}
