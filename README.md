<div align="center">
  <img src="https://raw.githubusercontent.com/jchristn/ParityKit/main/assets/logo.png" alt="ParityKit logo" width="192" height="192">
</div>

# ParityKit

[![NuGet](https://img.shields.io/nuget/v/ParityKit.svg)](https://www.nuget.org/packages/ParityKit/) [![Downloads](https://img.shields.io/nuget/dt/ParityKit.svg)](https://www.nuget.org/packages/ParityKit/) [![License](https://img.shields.io/badge/license-MIT-blue.svg)](https://github.com/jchristn/ParityKit/blob/main/LICENSE.md)

ParityKit is a Reed-Solomon library for .NET 8 and .NET 10. Cut a file into four shards, add two parity shards, put the six on
different disks, and any two disks can fail without losing a byte. The six shards take 1.5 times the space of the file. Keeping
three full copies survives the same two failures and takes 3 times the space.

It is written in C# with no native code and no dependencies.

## Which class to use

| You have | Use |
|---|---|
| Shards that may go missing: disks, servers, packets with a checksum | `ErasureCoder` |
| The same, with data too large for memory | `ErasureStreamCoder` |
| Short messages whose bytes may be wrong, and you don't know which | `ErrorCorrector` |

The difference between the first and the last row matters. `ErasureCoder` has to be told which shards are gone. If a shard is
present but its bytes are wrong, reconstruction gives wrong data without an error. Store a checksum with every shard, and treat a
shard that fails it as missing.

## Install

```bash
dotnet add package ParityKit
```

## Recover lost shards

```csharp
using ParityKit;

ErasureCoder coder = new ErasureCoder(dataShards: 4, parityShards: 2);

byte[] data = File.ReadAllBytes("photo.jpg");
byte[]?[] shards = coder.Split(data);   // 6 shards: 0 to 3 are data, 4 and 5 are parity

shards[1] = null;                       // lose any two
shards[4] = null;

coder.Reconstruct(shards);              // both are back
byte[] restored = coder.Join(shards!, data.Length);
```

Data shards hold the data unchanged, so as long as none of them is lost you can read the data without decoding anything. Use
`ReconstructData` when you don't need lost parity shards back.

Create one `ErasureCoder` for each shape and share it. It is thread-safe, and it remembers the decode matrices of recent loss
patterns.

### Your own buffers, or part of a shard

`Encode` also takes lists of `Memory<byte>`. `Recover` computes the shards you name from the shards you have, and the buffers may
cover any byte range, provided it is the same range in each. Reading 4 KiB from a lost 1 GiB shard therefore takes 4 KiB from each
of four others:

```csharp
int[] have = { 0, 2, 3, 5 };
int[] want = { 1 };
ReadOnlyMemory<byte>[] sources = new ReadOnlyMemory<byte>[4];
for (int i = 0; i < have.Length; i++) sources[i] = ReadRange(have[i], offset, 4096);

byte[] result = new byte[4096];
coder.Recover(have, sources, want, new Memory<byte>[] { result });
```

## Streams

`ErasureStreamCoder` works through the data in stripes, so memory use stays at one chunk for each shard (1 MiB unless you choose
otherwise).

```csharp
ErasureStreamCoder streams = new ErasureStreamCoder(coder);

long length = await streams.EncodeAsync(input, shardOutputs);           // one output stream for each shard
await streams.DecodeAsync(shardInputs, output, length);                 // null for each missing shard
await streams.RebuildAsync(shardInputs, replacements, length);          // writes only the lost shards
```

Shards contain nothing but chunks. The length of the data, the numbers of shards, and the chunk size are not in them, so save
those next to the shards. The last stripe has shorter chunks when the data doesn't fill it: the remaining bytes divided by the
number of data shards, rounded up, with zeros at the end.

## Correct damaged bytes

`ErrorCorrector` finds the damage itself. With 10 parity bytes it corrects up to 5 wrong bytes anywhere in the codeword, or up to
10 if you can say where they are.

```csharp
ErrorCorrector corrector = new ErrorCorrector(parityBytes: 10);
byte[] codeword = corrector.Encode(message);    // the message, then 10 parity bytes

codeword[3] ^= 0xFF;                            // damage in transit

if (corrector.TryDecode(codeword, out int corrected))
{
    ReadOnlySpan<byte> intact = codeword.AsSpan(0, message.Length);
}
```

A codeword is at most 255 bytes long, message and parity together. Damage far beyond the limit can occasionally look like some
other valid codeword, which is a property of every such code. Add a checksum to the message where that would hurt.

## Compatibility

Parity is part of your stored data, so its format will not change within version 1.

- `ErasureCoder` uses the polynomial 0x11D and a Cauchy matrix in which parity row `i`, column `j` is the inverse of
  `(k + i) xor j`, where `k` is the number of data shards. That is `gf_gen_cauchy1_matrix` of
  [Intel ISA-L](https://github.com/intel/isa-l), and the tests compare the parity with ISA-L 2.31.1 for ten shapes.
- Many other libraries use a Vandermonde matrix. Their parity shards are different, and the two can't be mixed.
- `ErrorCorrector` uses the polynomial 0x11D, the generator 2, and 0 as the first consecutive root, as QR codes and the Python
  package [reedsolo](https://pypi.org/project/reedsolo/) do.

## Speed

On one core of an Apple M5 Max, .NET 10, 1 MiB shards, measured for under a second each on 2026-12-19 as a rough guide. The
figures count data bytes, without parity.

| Shape | Encode | Recover two data shards |
|---|---|---|
| 4 + 2 | 10.0 GB/s | 4.3 GB/s |
| 10 + 4 | 5.0 GB/s | 7.5 GB/s |

The recovery figure includes allocating the recovered shards. Encoding takes longer with each parity shard you add.
`ErasureCoder.Acceleration` tells you which instructions are in use: AVX2 or SSSE3 on x64, AdvSimd on Arm64, or none.

## AOT support

Supported. The library uses no reflection or runtime code generation, and `src/Test.Aot` runs the whole test suite as a native AOT
binary.

## Try it

`src/Test` is an interactive console. Split a text into shards, lose or damage some, and repair them, or do the same with a file on
disk. Enter `?` for the commands.

```bash
dotnet run --project src/Test -c Release -f net10.0
```

## Tests

```bash
dotnet run --project src/Test.Automated -c Release -f net10.0
```

The suite recovers every possible loss pattern for every shape from 2 + 1 to 16 + 4, and compares results with ISA-L, reedsolo, and
arithmetic written separately from the library. Set `DOTNET_EnableAVX2=0` or `DOTNET_EnableHWIntrinsic=0` to run it on the slower
paths. `src/Test.Xunit3` and `src/Test.Nunit` run the same cases in an IDE.

## License

MIT. See [LICENSE.md](https://github.com/jchristn/ParityKit/blob/main/LICENSE.md).
