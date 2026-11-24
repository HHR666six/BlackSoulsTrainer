// Regenerate the embedded names from this game's RGSSAD v3 archive.
// Usage: node tools/export-item-names.mjs <Game.rgss3a> [trainer/ItemTable.cs]
import fs from 'node:fs';
import path from 'node:path';
import { fileURLToPath } from 'node:url';

export function extractItems(archive) {
  if (archive.length < 12 || archive.subarray(0, 8).toString('latin1') !== 'RGSSAD\0\x03')
    throw new Error('Expected an RGSSAD v3 archive');
  const key = (Math.imul(archive.readUInt32LE(8), 9) + 3) >>> 0;
  for (let pos = 12; pos + 16 <= archive.length;) {
    const offset = (archive.readUInt32LE(pos) ^ key) >>> 0;
    if (offset === 0) break;
    const size = (archive.readUInt32LE(pos + 4) ^ key) >>> 0;
    const fileKey = (archive.readUInt32LE(pos + 8) ^ key) >>> 0;
    const length = (archive.readUInt32LE(pos + 12) ^ key) >>> 0;
    if (!length || length > 1024 || pos + 16 + length > archive.length || offset + size > archive.length)
      throw new Error('Invalid archive entry');
    const name = Buffer.from(archive.subarray(pos + 16, pos + 16 + length));
    for (let i = 0; i < length; i++) name[i] ^= (key >>> (8 * (i % 4))) & 255;
    if (name.toString('utf8').replaceAll('\\', '/').toLowerCase() === 'data/items.rvdata2') {
      const data = Buffer.from(archive.subarray(offset, offset + size));
      let value = fileKey;
      for (let i = 0; i < size; i++) {
        data[i] ^= (value >>> (8 * (i % 4))) & 255;
        if (i % 4 === 3) value = (Math.imul(value, 7) + 3) >>> 0;
      }
      return data;
    }
    pos += 16 + length;
  }
  throw new Error('Data/Items.rvdata2 was not found');
}

export function parseMarshal(data) {
  let pos = 0;
  const objects = [], symbols = [];
  const byte = () => {
    if (pos >= data.length) throw new Error('Truncated Marshal data');
    return data[pos++];
  };
  const integer = () => {
    const c = byte(), signed = c < 128 ? c : c - 256;
    if (c === 0) return 0;
    if (signed > 4) return signed - 5;
    if (signed < -4) return signed + 5;
    let value = 0;
    for (let i = 0; i < Math.abs(signed); i++) value += byte() * 2 ** (8 * i);
    return signed < 0 ? value - 2 ** (8 * -signed) : value;
  };
  const bytes = (count) => {
    if (count < 0 || count > data.length - pos) throw new Error('Invalid Marshal byte count');
    const result = data.subarray(pos, pos + count);
    pos += count;
    return result;
  };
  const count = () => {
    const n = integer();
    if (n < 0 || n > data.length - pos) throw new Error('Invalid Marshal collection count');
    return n;
  };
  const link = (table) => {
    const index = integer();
    if (index < 0 || index >= table.length) throw new Error('Invalid Marshal reference');
    return table[index];
  };
  const remember = (value) => { objects.push(value); return value; };
  const symbol = () => {
    switch (byte()) {
      case 0x3a: { const value = bytes(integer()).toString('utf8'); symbols.push(value); return value; }
      case 0x3b: return link(symbols);
      default: throw new Error('Expected a Marshal symbol');
    }
  };
  function read(depth = 0) {
    if (depth > 200) throw new Error('Marshal nesting limit exceeded');
    const tag = byte();
    switch (tag) {
      case 0x30: return null;
      case 0x54: return true;
      case 0x46: return false;
      case 0x69: return integer();
      case 0x3a: case 0x3b: pos--; return symbol();
      case 0x22: return remember(bytes(integer()).toString('utf8'));
      case 0x40: return link(objects);
      case 0x5b: {
        const n = count(), result = remember([]);
        for (let i = 0; i < n; i++) result.push(read(depth + 1));
        return result;
      }
      case 0x7b: {
        const n = count(), result = remember(new Map());
        for (let i = 0; i < n; i++) result.set(read(depth + 1), read(depth + 1));
        return result;
      }
      case 0x49: {
        // IVAR adds metadata to an existing object. It does NOT occupy a
        // second object-table slot; doing so shifts all later @ references.
        const value = read(depth + 1), n = count();
        for (let i = 0; i < n; i++) { symbol(); read(depth + 1); }
        return value;
      }
      case 0x6f: {
        const cls = symbol(), n = count(), result = remember({ __class: cls });
        for (let i = 0; i < n; i++) result[symbol()] = read(depth + 1);
        return result;
      }
      case 0x75: {
        const cls = symbol(), raw = bytes(integer());
        return remember({ __class: cls, raw });
      }
      case 0x55: {
        const result = remember({ __class: symbol() });
        result.value = read(depth + 1);
        return result;
      }
      case 0x66: return remember(Number(bytes(integer()).toString('ascii')));
      default: throw new Error(`Unsupported Marshal tag 0x${tag.toString(16)} at ${pos - 1}`);
    }
  }
  if (byte() !== 4 || byte() !== 8) throw new Error('Expected Ruby Marshal 4.8');
  const result = read();
  if (pos !== data.length) throw new Error('Trailing Marshal bytes');
  return result;
}

export function itemNames(data) {
  const items = parseMarshal(data);
  if (!Array.isArray(items) || items[0] !== null) throw new Error('Invalid Items database');
  const names = new Map();
  for (let i = 1; i < items.length; i++) {
    const item = items[i];
    if (item?.__class !== 'RPG::Item' || item['@id'] !== i || typeof item['@name'] !== 'string')
      throw new Error(`Invalid item at slot ${i}`);
    if (item['@name'].trim()) names.set(i, item['@name']);
  }
  return { names, slots: items.length - 1 };
}

export function generateTable({ names, slots }) {
  return `// Generated by tools/export-item-names.mjs. Do not edit by hand.
namespace BlackSoulsTrainer;

/// <summary>
/// Items.rvdata2：${slots} 个物品槽位，其中 ${names.size} 个具有非空名称。
/// 保留原始名称；真正的空名称和未知编号使用兜底显示。
/// </summary>
public static class ItemTable
{
    private static readonly Dictionary<int, string> Names = new()
    {
${[...names].map(([id, name]) => `        [${id}] = ${JSON.stringify(name)},`).join('\n')}
    };

    public static string NameOf(int id)
        => Names.TryGetValue(id, out var name) ? name : $"物品#{id}";

    public static int Count => Names.Count;
}
`;
}

if (process.argv[1] && path.resolve(process.argv[1]) === fileURLToPath(import.meta.url)) {
  if (!process.argv[2]) throw new Error('Usage: node tools/export-item-names.mjs <Game.rgss3a> [output.cs]');
  const database = extractItems(fs.readFileSync(process.argv[2]));
  const result = itemNames(database);
  const output = process.argv[3] ?? fileURLToPath(new URL('../trainer/ItemTable.cs', import.meta.url));
  fs.writeFileSync(output, generateTable(result), 'utf8');
  console.log(`Generated ${result.names.size} names from ${result.slots} slots: ${output}`);
}
