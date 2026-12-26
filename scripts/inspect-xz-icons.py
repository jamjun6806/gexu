"""Read-only PE evidence for the installed desktop tool; never loads its DLLs."""
import hashlib
import json
import re
import struct
import sys
from pathlib import Path
sys.path.insert(0, str(Path(__file__).resolve().parent.parent / '.tools' / 'binary-analysis'))
from capstone import Cs, CS_ARCH_X86, CS_MODE_64

result = {}
for name in ('XZDesktopImpl64.dll', 'XZShellHelper64.dll', 'MMHelper.201764_MT.dll', 'CommonDataDesktop.dll', 'DuiLib64.dll', 'DUIThink.201764_MT.dll'):
    path = Path('D:/APP/XZDesktop') / name
    data = path.read_bytes()
    def u16(p): return struct.unpack_from('<H', data, p)[0]
    def u32(p): return struct.unpack_from('<I', data, p)[0]
    def u64(p): return struct.unpack_from('<Q', data, p)[0]
    pe = u32(0x3c)
    optional = pe + 24
    bits = 64 if u16(optional) == 0x20b else 32
    word = u64 if bits == 64 else u32
    directory = optional + (112 if u16(optional) == 0x20b else 96)
    sections = optional + u16(pe + 20)
    def offset(rva):
        for i in range(u16(pe + 6)):
            section = sections + 40 * i
            virtual, size, raw = u32(section + 12), max(u32(section + 8), u32(section + 16)), u32(section + 20)
            if virtual <= rva < virtual + size: return raw + rva - virtual
        return rva
    def text_at(p): return data[p:data.index(b'\0', p)].decode('ascii', 'replace')
    imports = []
    p = offset(u32(directory + 8))
    while u32(p + 12):
        module = text_at(offset(u32(p + 12)))
        table = offset(u32(p) or u32(p + 16))
        while word(table):
            entry = word(table)
            if not entry >> (bits - 1):
                symbol = text_at(offset(entry) + 2)
                if re.search('Icon(?:@|W|A|Ex|$)|ImageList|Cache|Async|Thread|Drop', symbol, re.I): imports.append([module, symbol])
            table += bits // 8
        p += 20
    exports = []
    export_rva = u32(directory)
    if export_rva:
        p = offset(export_rva)
        names, ordinals, functions = offset(u32(p + 32)), offset(u32(p + 36)), offset(u32(p + 28))
        for i in range(u32(p + 24)):
            symbol = text_at(offset(u32(names + i * 4)))
            if re.search('Icon(?:@|W|A|Ex|$)|ImageList|Cache', symbol, re.I):
                exports.append(dict(Symbol=symbol, RVA=hex(u32(functions + 4 * u16(ordinals + i * 2)))))
    strings = []
    for value in re.findall(rb'[ -~]{6,}', data):
        if len(value) < 200 and re.search(rb'(IconCache|CacheIcon|LoadIcon|GetFileIcon|ExtractIcon|IconManager|IconLoader|IconThread)', value, re.I):
            strings.append(value.decode('ascii'))
    excerpts = []
    if bits == 64 and name == 'DuiLib64.dll':
        decoder = Cs(CS_ARCH_X86, CS_MODE_64)
        for symbol in exports:
            if '?DrawItemIcon@CListElementUI' not in symbol['Symbol']: continue
            rva = int(symbol['RVA'], 16)
            instructions = []
            for instruction in decoder.disasm(data[offset(rva):offset(rva) + 512], u64(optional + 24) + rva):
                instructions.append(f'{instruction.address:x}: {instruction.mnemonic} {instruction.op_str}')
                if instruction.mnemonic == 'ret': break
            excerpts.append(dict(Symbol=symbol['Symbol'], Instructions=instructions))
    result[name] = dict(SHA256=hashlib.sha256(data).hexdigest(), Imports=imports, Exports=exports, Strings=sorted(set(strings)), Disassembly=excerpts)
output = Path(__file__).resolve().parent.parent / 'artifacts' / 'xz-icon-binary-evidence.json'
output.write_text(json.dumps(result, ensure_ascii=False, indent=2), encoding='utf-8')
for name, evidence in result.items():
    print(name, 'imports', len(evidence['Imports']), 'exports', len(evidence['Exports']))
    print('\n'.join(evidence['Strings'][:24]))
