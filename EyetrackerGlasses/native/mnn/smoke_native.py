#!/usr/bin/env python3
"""Check the MNN C ABI with the analytic FP32 model from make_fixture.py."""
import ctypes as c
from pathlib import Path
import sys

library, model_path = map(Path, sys.argv[1:3])
lib = c.CDLL(str(library.resolve()))
assert lib.mnn_bridge_abi_version() == 2
lib.mnn_create.argtypes = [c.c_void_p, c.c_size_t, c.c_int, c.c_int, c.c_void_p, c.c_size_t]
lib.mnn_create.restype = c.c_void_p
lib.mnn_destroy.argtypes = [c.c_void_p]
lib.mnn_destroy.restype = None
lib.mnn_active_backend.argtypes = [c.c_void_p]
lib.mnn_input_info.argtypes = [c.c_void_p, c.POINTER(c.c_int), c.c_int, c.POINTER(c.c_int), c.POINTER(c.c_int)]
lib.mnn_run.argtypes = [c.c_void_p, c.POINTER(c.c_float), c.c_int, c.c_void_p, c.c_size_t]
lib.mnn_output_count.argtypes = [c.c_void_p]
lib.mnn_output_info.argtypes = [c.c_void_p, c.c_int, c.POINTER(c.c_int), c.c_int,
                               c.POINTER(c.c_int), c.POINTER(c.c_int), c.c_void_p, c.c_size_t]
lib.mnn_output_copy.argtypes = [c.c_void_p, c.c_int, c.POINTER(c.c_float), c.c_int]
data = c.create_string_buffer(model_path.read_bytes())
error = c.create_string_buffer(4096)
backends = {0: "Cpu", 1: "OpenCL", 2: "CoreML"}

for prefer_acceleration in (0, 1):
    ctx = lib.mnn_create(data, len(data) - 1, 2, prefer_acceleration, error, len(error))
    assert ctx, error.value.decode()
    try:
        dims = (c.c_int * 8)()
        count, nhwc = c.c_int(), c.c_int()
        rank = lib.mnn_input_info(ctx, dims, 8, c.byref(count), c.byref(nhwc))
        assert rank == 4 and list(dims)[:rank] == [1, 3, 2, 2] and count.value == 12 and nhwc.value == 0
        values = (c.c_float * 12)(*[i - 6 for i in range(12)])
        assert lib.mnn_run(ctx, values, 11, error, len(error)) == -1
        assert lib.mnn_output_count(ctx) == 0
        assert lib.mnn_run(ctx, values, 12, error, len(error)) == 0, error.value.decode()
        active = backends[lib.mnn_active_backend(ctx)]
        if not prefer_acceleration:
            assert active == "Cpu", active
        elif len(sys.argv) == 4:
            assert active == sys.argv[3], f"Expected {sys.argv[3]}, got {active}"
        assert lib.mnn_output_count(ctx) == 2
        names = set()
        for index in range(2):
            name = c.create_string_buffer(4096)
            rank = lib.mnn_output_info(ctx, index, dims, 8, c.byref(count), c.byref(nhwc), name, len(name))
            assert rank == 4 and list(dims)[:rank] == [1, 3, 2, 2] and count.value == 12
            output = (c.c_float * 12)()
            assert lib.mnn_output_copy(ctx, index, output, 11) == -1
            assert lib.mnn_output_copy(ctx, index, output, 12) == 0
            names.add(name.value)
            expected = [max(0, i - 6) if name.value == b"relu" else (i - 6) * .5 + .25 for i in range(12)]
            assert all(abs(a - b) < 1e-5 for a, b in zip(output, expected)), (active, name.value, list(output), expected)
        assert names == {b"affine", b"relu"}, names
        assert lib.mnn_output_copy(ctx, -1, (c.c_float * 12)(), 12) == -1
        print(f"PASS: native ABI, FP32 values and layout, auto={bool(prefer_acceleration)}, active={active}")
    finally:
        lib.mnn_destroy(ctx)
