namespace Test
{
    using System;
    using System.Diagnostics;
    using System.IO;
    using System.Linq;
    using System.Security.Cryptography;
    using System.Text;
    using System.Threading.Tasks;

    using GetSomeInput;
    using ParityKit;

    /// <summary>
    /// Interactive test console.
    /// </summary>
    public static class Program
    {
        #region Private-Members

        private static bool _RunForever = true;
        private static ErasureCoder _Coder = new ErasureCoder(4, 2);
        private static byte[] _Data = Array.Empty<byte>();
        private static byte[]?[] _Shards = Array.Empty<byte[]?>();
        private static string _File = "";

        #endregion

        #region Entrypoint

        /// <summary>
        /// Main.
        /// </summary>
        /// <param name="args">Command-line arguments. None are used.</param>
        /// <returns>A task that completes when the user quits.</returns>
        public static async Task Main(string[] args)
        {
            Load(Encoding.UTF8.GetBytes("The quick brown fox jumps over the lazy dog"));
            Welcome();
            Menu();

            while (_RunForever)
            {
                string userInput = Inputty.GetString("Command [?/help]:", null, false);

                try
                {
                    switch (userInput.Trim().ToLowerInvariant())
                    {
                        case "?":
                        case "help":
                            Menu();
                            break;
                        case "q":
                            _RunForever = false;
                            break;
                        case "c":
                        case "cls":
                            Console.Clear();
                            break;
                        case "shape":
                            SetShape();
                            break;
                        case "text":
                            Load(Encoding.UTF8.GetBytes(Inputty.GetString("Text:", "The quick brown fox jumps over the lazy dog", false)));
                            ShowShards();
                            break;
                        case "random":
                            LoadRandom();
                            break;
                        case "show":
                            ShowShards();
                            break;
                        case "lose":
                            Lose();
                            break;
                        case "damage":
                            Damage();
                            break;
                        case "verify":
                            Verify();
                            break;
                        case "repair":
                            Repair();
                            break;
                        case "join":
                            Join();
                            break;
                        case "encode":
                            await EncodeFile().ConfigureAwait(false);
                            break;
                        case "decode":
                            await DecodeFile().ConfigureAwait(false);
                            break;
                        case "rebuild":
                            await RebuildFile().ConfigureAwait(false);
                            break;
                        case "correct":
                            Correct();
                            break;
                        case "bench":
                            Benchmark();
                            break;
                        default:
                            Console.WriteLine("Unknown command.  Enter ? for the list.");
                            break;
                    }
                }
                catch (Exception e)
                {
                    Console.WriteLine(Environment.NewLine + e.GetType().Name + ": " + e.Message + Environment.NewLine);
                }
            }
        }

        #endregion

        #region Private-Methods

        private static void Welcome()
        {
            Console.WriteLine("");
            Console.WriteLine("ParityKit Test Console");
            Console.WriteLine("");
            Console.WriteLine("Currently using:");
            Console.WriteLine("| Shape        : " + Shape());
            Console.WriteLine("| Acceleration : " + ErasureCoder.Acceleration);
        }

        private static void Menu()
        {
            Console.WriteLine("");
            Console.WriteLine("Available commands:");
            Console.WriteLine("  ?              Help, this menu");
            Console.WriteLine("  q              Exit the application");
            Console.WriteLine("  cls            Clear the console");
            Console.WriteLine("  shape          Set the number of data and parity shards, currently " + Shape());
            Console.WriteLine("");
            Console.WriteLine("Shards in memory, currently " + _Data.Length + " bytes of data:");
            Console.WriteLine("  text           Split a text into shards");
            Console.WriteLine("  random         Split random data into shards");
            Console.WriteLine("  show           Show the shards");
            Console.WriteLine("  lose           Lose a shard");
            Console.WriteLine("  damage         Change one byte of a shard without marking it as lost");
            Console.WriteLine("  verify         Check that the parity belongs to the data");
            Console.WriteLine("  repair         Reconstruct the lost shards");
            Console.WriteLine("  join           Put the data back together and compare it with the original");
            Console.WriteLine("");
            Console.WriteLine("Files:");
            Console.WriteLine("  encode         Write the shards of a file next to it");
            Console.WriteLine("  decode         Restore a file from its shards. Delete some of them first");
            Console.WriteLine("  rebuild        Write the missing shards of a file again");
            Console.WriteLine("");
            Console.WriteLine("Other:");
            Console.WriteLine("  correct        Damage a short message at random positions and correct it");
            Console.WriteLine("  bench          Time the current shape with 1 MiB shards, for about two seconds");
            Console.WriteLine("");
        }

        private static string Shape()
        {
            return _Coder.DataShards + " data + " + _Coder.ParityShards + " parity";
        }

        private static void SetShape()
        {
            int data = Inputty.GetInteger("Data shards:", _Coder.DataShards, true, false);
            int parity = Inputty.GetInteger("Parity shards:", _Coder.ParityShards, true, false);
            _Coder = new ErasureCoder(data, parity);
            Load(_Data);
            ShowShards();
        }

        private static void Load(byte[] data)
        {
            _Data = data;
            _Shards = _Coder.Split(data);
        }

        private static void LoadRandom()
        {
            byte[] data = new byte[Inputty.GetInteger("Bytes:", 1000000, true, true)];
            Random.Shared.NextBytes(data);
            Load(data);
            ShowShards();
        }

        private static void ShowShards()
        {
            Console.WriteLine("");
            Console.WriteLine(Shape() + ", " + _Data.Length + " bytes of data, " + _Coder.GetShardLength(_Data.Length) + " bytes in each shard");

            for (int i = 0; i < _Shards.Length; i++)
            {
                string kind = i < _Coder.DataShards ? "data  " : "parity";
                Console.WriteLine("| " + i.ToString().PadLeft(3) + " " + kind + " : " + Describe(_Shards[i]));
            }

            Console.WriteLine("");
        }

        private static string Describe(byte[]? bytes)
        {
            if (bytes == null) return "(lost)";
            return Convert.ToHexString(bytes, 0, Math.Min(bytes.Length, 24)).ToLowerInvariant() + (bytes.Length > 24 ? "..." : "");
        }

        private static int AskForShard()
        {
            int index = Inputty.GetInteger("Shard (0 to " + (_Shards.Length - 1) + "):", 0, true, true);
            if (index >= _Shards.Length) throw new ArgumentException("There is no shard " + index + ".");
            return index;
        }

        private static void Lose()
        {
            _Shards[AskForShard()] = null;
            int lost = _Shards.Count(s => s == null);
            Console.WriteLine(lost + " lost, " + _Coder.ParityShards + " can be recovered.");
        }

        private static void Damage()
        {
            int index = AskForShard();
            byte[]? shard = _Shards[index];
            if (shard == null || shard.Length < 1) throw new InvalidOperationException("Shard " + index + " has no bytes to damage.");
            int position = Random.Shared.Next(shard.Length);
            shard[position] ^= (byte)Random.Shared.Next(1, 256);
            Console.WriteLine("Changed byte " + position + " of shard " + index + ". Only 'verify' notices. Use 'lose' on the shard, then 'repair'.");
        }

        private static void Verify()
        {
            if (_Shards.Any(s => s == null)) throw new InvalidOperationException("Shards are lost. Use 'repair' first.");
            Console.WriteLine(_Coder.Verify(_Shards!) ? "The parity belongs to the data." : "At least one shard is wrong.");
        }

        private static void Repair()
        {
            int lost = _Shards.Count(s => s == null);
            Stopwatch stopwatch = Stopwatch.StartNew();
            _Coder.Reconstruct(_Shards);
            Console.WriteLine("Reconstructed " + lost + " shards in " + stopwatch.Elapsed.TotalMilliseconds.ToString("F2") + " ms.");
            ShowShards();
        }

        private static void Join()
        {
            byte[] joined = _Coder.Join(_Shards!, _Data.Length);
            Console.WriteLine(joined.AsSpan().SequenceEqual(_Data) ? "The data is the same as the original." : "The data DIFFERS from the original.");
            if (joined.Length <= 1000) Console.WriteLine(Encoding.UTF8.GetString(joined));
        }

        private static string AskForFile()
        {
            string file = Inputty.GetString("File:", _File.Length > 0 ? _File : null, false);
            _File = Path.GetFullPath(file);
            return _File;
        }

        private static string ShardFile(string file, int index)
        {
            return file + ".shard" + index;
        }

        private static async Task EncodeFile()
        {
            string file = AskForFile();
            ErasureStreamCoder streams = new ErasureStreamCoder(_Coder);
            Stream[] outputs = new Stream[_Coder.TotalShards];
            long length;

            using (FileStream input = File.OpenRead(file))
            {
                if (Enumerable.Range(0, outputs.Length).Any(i => File.Exists(ShardFile(file, i)))
                    && !Inputty.GetBoolean("Shards of this file exist. Overwrite them?", false)) return;

                try
                {
                    for (int i = 0; i < outputs.Length; i++) outputs[i] = File.Create(ShardFile(file, i));
                    length = await streams.EncodeAsync(input, outputs).ConfigureAwait(false);
                }
                finally
                {
                    Close(outputs);
                }
            }

            Console.WriteLine("Wrote " + outputs.Length + " shards of " + streams.GetShardLength(length) + " bytes: " + ShardFile(file, 0) + " and so on.");
            Console.WriteLine("Remember the length of the file, " + length + " bytes, and the shape, " + Shape() + ". Shards do not hold them.");
        }

        private static long AskForLength(string file)
        {
            string known = File.Exists(file) ? new FileInfo(file).Length.ToString() : "";
            string answer = Inputty.GetString("Length of the original file in bytes:", known.Length > 0 ? known : null, false);
            if (!Int64.TryParse(answer, out long length) || length < 0) throw new ArgumentException("'" + answer + "' is not a length.");
            return length;
        }

        private static Stream?[] OpenShards(ErasureStreamCoder streams, string file, long length)
        {
            Stream?[] inputs = new Stream?[_Coder.TotalShards];

            try
            {
                for (int i = 0; i < inputs.Length; i++)
                {
                    string shard = ShardFile(file, i);
                    string state = "present";

                    if (!File.Exists(shard)) state = "missing";
                    else if (new FileInfo(shard).Length != streams.GetShardLength(length)) state = "wrong length, treated as missing";
                    else inputs[i] = File.OpenRead(shard);

                    Console.WriteLine("| " + Path.GetFileName(shard) + " : " + state);
                }

                return inputs;
            }
            catch
            {
                Close(inputs);
                throw;
            }
        }

        private static async Task DecodeFile()
        {
            string file = AskForFile();
            long length = AskForLength(file);
            string target = Path.GetFullPath(Inputty.GetString("Restore to:", file + ".restored", false));
            if (File.Exists(target) && !Inputty.GetBoolean("That file exists. Overwrite it?", false)) return;

            ErasureStreamCoder streams = new ErasureStreamCoder(_Coder);
            Stream?[] inputs = OpenShards(streams, file, length);

            try
            {
                // Checked here too, so that a hopeless attempt does not empty an existing file.
                int present = inputs.Count(s => s != null);
                if (present < _Coder.DataShards) throw new InsufficientShardsException(_Coder.DataShards, present);

                using (FileStream output = File.Create(target))
                {
                    await streams.DecodeAsync(inputs, output, length).ConfigureAwait(false);
                }
            }
            finally
            {
                Close(inputs);
            }

            Console.WriteLine("Restored " + length + " bytes to " + target);

            if (File.Exists(file) && target != file)
                Console.WriteLine(SameContent(file, target) ? "It is the same as the original." : "It DIFFERS from the original.");
        }

        private static async Task RebuildFile()
        {
            string file = AskForFile();
            long length = AskForLength(file);
            ErasureStreamCoder streams = new ErasureStreamCoder(_Coder);
            Stream?[] inputs = OpenShards(streams, file, length);
            Stream?[] outputs = new Stream?[inputs.Length];
            int rebuilt = 0;

            try
            {
                int present = inputs.Count(s => s != null);
                if (present < _Coder.DataShards) throw new InsufficientShardsException(_Coder.DataShards, present);

                for (int i = 0; i < inputs.Length; i++)
                {
                    if (inputs[i] != null) continue;
                    outputs[i] = File.Create(ShardFile(file, i));
                    rebuilt++;
                }

                await streams.RebuildAsync(inputs, outputs, length).ConfigureAwait(false);
            }
            finally
            {
                Close(inputs);
                Close(outputs);
            }

            Console.WriteLine("Rebuilt " + rebuilt + " shards.");
        }

        private static void Close(Stream?[] streams)
        {
            foreach (Stream? stream in streams) stream?.Dispose();
        }

        private static bool SameContent(string first, string second)
        {
            return Hash(first).AsSpan().SequenceEqual(Hash(second));
        }

        private static byte[] Hash(string file)
        {
            using (FileStream stream = File.OpenRead(file))
            {
                return SHA256.HashData(stream);
            }
        }

        private static void Correct()
        {
            byte[] message = Encoding.UTF8.GetBytes(Inputty.GetString("Message:", "Hello, world", false));
            ErrorCorrector corrector = new ErrorCorrector(Inputty.GetInteger("Parity bytes:", 10, true, false));
            byte[] original = corrector.Encode(message);
            int damaged = Math.Min(Inputty.GetInteger("Bytes to damage:", corrector.ParityBytes / 2, true, true), original.Length);

            byte[] codeword = (byte[])original.Clone();
            int[] positions = Enumerable.Range(0, codeword.Length).ToArray();
            Random.Shared.Shuffle(positions);
            for (int i = 0; i < damaged; i++) codeword[positions[i]] ^= (byte)Random.Shared.Next(1, 256);

            Console.WriteLine("");
            Console.WriteLine("| Codeword  : " + Convert.ToHexString(original).ToLowerInvariant());
            Console.WriteLine("| Damaged   : " + Convert.ToHexString(codeword).ToLowerInvariant());

            if (!corrector.TryDecode(codeword, out int corrected))
            {
                Console.WriteLine("| Result    : too much damage, at most " + (corrector.ParityBytes / 2) + " bytes can be corrected");
            }
            else
            {
                Console.WriteLine("| Corrected : " + Convert.ToHexString(codeword).ToLowerInvariant());
                Console.WriteLine("| Message   : " + Encoding.UTF8.GetString(codeword, 0, message.Length));
                Console.WriteLine("| Result    : " + corrected + " bytes corrected, " + (codeword.AsSpan().SequenceEqual(original) ? "same as the original" : "DIFFERS from the original"));
            }

            Console.WriteLine("");
        }

        private static void Benchmark()
        {
            byte[] data = new byte[_Coder.DataShards * 1048576];
            Random.Shared.NextBytes(data);
            byte[][] shards = _Coder.Split(data);
            int lost = Math.Min(_Coder.DataShards, _Coder.ParityShards);

            Console.WriteLine("");
            Console.WriteLine("| Encode                 : " + Measure(data.Length, () => _Coder.Encode(shards)));
            Console.WriteLine(("| Recover " + lost + " data shards").PadRight(24) + " : " + Measure(data.Length, () =>
            {
                byte[]?[] damaged = shards.ToArray();
                for (int i = 0; i < lost; i++) damaged[i] = null;
                _Coder.ReconstructData(damaged);
            }));
            Console.WriteLine("");
        }

        private static string Measure(int bytes, Action action)
        {
            // Run for a while first: .NET optimizes a method only after it has been in use for a moment.
            Stopwatch stopwatch = Stopwatch.StartNew();
            while (stopwatch.ElapsedMilliseconds < 500) action();
            stopwatch.Restart();
            int count = 0;

            while (stopwatch.ElapsedMilliseconds < 500)
            {
                action();
                count++;
            }

            return (count * (double)bytes / stopwatch.Elapsed.TotalSeconds / 1e9).ToString("F2") + " GB/s of data";
        }

        #endregion
    }
}
