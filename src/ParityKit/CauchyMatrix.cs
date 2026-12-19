namespace ParityKit
{
    using System;

    /// <summary>
    /// The generator matrix: an identity matrix for the data shards, then one Cauchy row for each parity shard. Parity row i,
    /// column j is the inverse of (k + i) xor j, as in gf_gen_cauchy1_matrix of Intel ISA-L.
    /// </summary>
    internal static class CauchyMatrix
    {
        internal static byte[] BuildRow(int shardIndex, int dataShards)
        {
            byte[] row = new byte[dataShards];

            if (shardIndex < dataShards)
            {
                row[shardIndex] = 1;
                return row;
            }

            for (int column = 0; column < dataShards; column++)
            {
                row[column] = GaloisField256.Inverse((byte)(shardIndex ^ column));
            }

            return row;
        }

        /// <summary>
        /// Invert a square matrix with Gauss-Jordan elimination. The rows of the input are changed.
        /// </summary>
        internal static byte[][] Invert(byte[][] matrix)
        {
            int size = matrix.Length;
            byte[][] inverse = new byte[size][];

            for (int i = 0; i < size; i++)
            {
                inverse[i] = new byte[size];
                inverse[i][i] = 1;
            }

            for (int column = 0; column < size; column++)
            {
                int pivotRow = column;
                while (pivotRow < size && matrix[pivotRow][column] == 0) pivotRow++;
                if (pivotRow == size) throw new InvalidOperationException("The decode matrix cannot be inverted.");

                if (pivotRow != column)
                {
                    byte[] row = matrix[column];
                    matrix[column] = matrix[pivotRow];
                    matrix[pivotRow] = row;
                    row = inverse[column];
                    inverse[column] = inverse[pivotRow];
                    inverse[pivotRow] = row;
                }

                byte scale = GaloisField256.Inverse(matrix[column][column]);

                for (int i = 0; i < size; i++)
                {
                    matrix[column][i] = GaloisField256.Multiply(matrix[column][i], scale);
                    inverse[column][i] = GaloisField256.Multiply(inverse[column][i], scale);
                }

                for (int row = 0; row < size; row++)
                {
                    if (row == column) continue;
                    byte factor = matrix[row][column];
                    if (factor == 0) continue;
                    GaloisKernel.MultiplyAdd(factor, matrix[column], matrix[row]);
                    GaloisKernel.MultiplyAdd(factor, inverse[column], inverse[row]);
                }
            }

            return inverse;
        }
    }
}
