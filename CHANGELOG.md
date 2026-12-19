# Changelog

ParityKit follows [Semantic Versioning](https://semver.org).

## 1.0.0 - 2026-12-19

First release.

- `ErasureCoder`: systematic Reed-Solomon erasure coding with a Cauchy matrix over GF(2^8), for up to 256 shards. It encodes,
  verifies, and reconstructs shards, and `Recover` computes any byte range of a lost shard. Parity is the same as that of Intel
  ISA-L with `gf_gen_cauchy1_matrix`.
- `ErasureStreamCoder`: encode, decode, and rebuild streams of any length in stripes.
- `ErrorCorrector`: Reed-Solomon forward error correction of damaged bytes at unknown positions, in codewords of up to 255
  bytes.
- `GaloisField256`: the arithmetic underneath.
- Vectorized with AVX2, SSSE3, and AdvSimd, with a plain version for other processors.
- .NET 8 and .NET 10, native AOT, no dependencies.
