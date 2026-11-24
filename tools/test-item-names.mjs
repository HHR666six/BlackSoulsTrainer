import assert from 'node:assert/strict';
import { test } from 'node:test';
import { extractItems, parseMarshal, itemNames } from './export-item-names.mjs';

const b = (...parts) => Buffer.concat(parts.map(p => typeof p === 'string' ? Buffer.from(p) : Buffer.isBuffer(p) ? p : Buffer.from([p])));
const num = n => b(n === 0 ? 0 : n + 5);
const sym = s => b(':', num(Buffer.byteLength(s)), s);
const str = s => b('"', num(Buffer.byteLength(s)), s);
const ivar = s => b('I', str(s), num(1), sym('E'), 'T');
const item = (id, name) => b('o', sym('RPG::Item'), num(2), sym('@id'), 'i', num(id), sym('@name'), name);

test('IVAR metadata does not shift shared string references', () => {
  const data = b(4, 8, '[', num(4), ivar('重复名称'), ivar('另一个名称'), '@', num(1), '@', num(2));
  assert.deepEqual(parseMarshal(data), ['重复名称', '另一个名称', '重复名称', '另一个名称']);
});

test('item names can reuse earlier strings while empty slots stay empty', () => {
  // Object indices: array=0, item1=1, name1=2, item2=3, item3=4, name3=5.
  const data = b(4, 8, '[', num(4), '0', item(1, ivar('童话【小红帽】')), item(2, b('@', num(2))), item(3, ivar('')));
  const result = itemNames(data);
  assert.equal(result.slots, 3);
  assert.deepEqual([...result.names], [[1, '童话【小红帽】'], [2, '童话【小红帽】']]);
});

test('archive extraction uses the full file key with RGSSAD v3', () => {
  const payload = b(4, 8, '[', num(1), '0');
  const seed = 31001, key = (Math.imul(seed, 9) + 3) >>> 0, fileKey = 0x8abcdef1;
  const name = Buffer.from('Data\\Items.rvdata2'), offset = 12 + 16 + name.length + 16;
  const archive = Buffer.alloc(offset + payload.length);
  archive.write('RGSSAD\0\x03', 0, 'latin1'); archive.writeUInt32LE(seed, 8);
  [offset, payload.length, fileKey, name.length].forEach((value, i) => archive.writeUInt32LE((value ^ key) >>> 0, 12 + i * 4));
  for (let i = 0; i < name.length; i++) archive[28 + i] = name[i] ^ ((key >>> (8 * (i % 4))) & 255);
  let value = fileKey;
  for (let i = 0; i < payload.length; i++) {
    archive[offset + i] = payload[i] ^ ((value >>> (8 * (i % 4))) & 255);
    if (i % 4 === 3) value = (Math.imul(value, 7) + 3) >>> 0;
  }
  assert.deepEqual(extractItems(archive), payload);
});

test('invalid references, mismatched item ids and truncated data fail', () => {
  assert.throws(() => parseMarshal(b(4, 8, '@', num(1))), /reference/);
  assert.throws(() => parseMarshal(b(4, 8, '"', num(10), 'x')), /byte count/);
  assert.throws(() => itemNames(b(4, 8, '[', num(2), '0', item(2, str('name')))), /slot 1/);
});
