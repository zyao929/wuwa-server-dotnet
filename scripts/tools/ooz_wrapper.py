#!/usr/bin/env python3
# -*- coding: utf-8 -*-
"""ooz (Kraken) 解压的 ctypes 封装。

libooz.so 由 /tmp/oozsrc 的 kraken.cpp 编译而来，提供 ooz_kraken()。
"""
import ctypes, os

LIB = os.environ.get('OOZ_LIB', os.path.join(os.path.dirname(os.path.abspath(__file__)), 'libooz.so'))
SAFE_SPACE = 64          # kraken.cpp: 解压器会写出目标缓冲区之外

_lib = None


def lib():
    global _lib
    if _lib is None:
        _lib = ctypes.CDLL(LIB)
        _lib.ooz_kraken.restype = ctypes.c_int
        _lib.ooz_kraken.argtypes = [ctypes.c_char_p, ctypes.c_ulong,
                                    ctypes.c_char_p, ctypes.c_ulong]
    return _lib


def is_kraken(head: bytes) -> bool:
    """Kraken_ParseHeader: 首字节低 4 位必须是 0xC，且第二字节 decoder_type ∈ {5,6,10,11,12}"""
    if len(head) < 2:
        return False
    b = head[0]
    if (b & 0xF) != 0xC:
        return False
    if ((b >> 4) & 3) != 0:
        return False
    return (head[1] & 0x7F) in (5, 6, 10, 11, 12)


def decompress(src: bytes, dst_len: int) -> bytes:
    """解压一个 Oodle/Kraken 块。失败抛异常。"""
    if dst_len == 0:
        return b''
    s = ctypes.create_string_buffer(src, len(src))
    d = ctypes.create_string_buffer(dst_len + SAFE_SPACE)
    n = lib().ooz_kraken(s, len(src), d, dst_len)
    if n < 0:
        raise ValueError(f'kraken 解压失败 (src={len(src)}, dst={dst_len})')
    return d.raw[:n]


def decompress_blocks(blob_reader, blocks, usize, block_size):
    """按 UE pak 的分块解压。

    blob_reader(start, len) -> bytes     从 pak 里读原始数据
    blocks      [(start, len), ...]      每块的 (偏移, 压缩长度)
    usize       解压后总长度
    block_size  每块解压后的长度（最后一块可能更短）
    """
    out = bytearray()
    for i, (start, clen) in enumerate(blocks):
        raw = min(block_size, usize - i * block_size)
        if raw <= 0:
            break
        comp = blob_reader(start, clen)
        out += decompress(comp, raw)
    return bytes(out)
