using System;
using System.Numerics;

namespace HyPlayer.UWP.Chopin.Utils
{
    public static class InPlaceFFT
    {
        public static void Transform(Complex[] data)
        {
            var n = data.Length;
            // 位反转置换 (Bit-reversal permutation)
            var j = 0;
            for (var i = 0; i < n - 1; i++)
            {
                if (i < j)
                {
                    (data[i], data[j]) = (data[j], data[i]);
                }
                var m = n / 2;
                while (m >= 1 && j >= m) { j -= m; m /= 2; }
                j += m;
            }
            // 蝶形运算 (Butterfly updates)
            for (var m = 2; m <= n; m <<= 1)
            {
                var wM = Complex.FromPolarCoordinates(1, -2.0 * Math.PI / m);
                for (var k = 0; k < n; k += m)
                {
                    var w = Complex.One;
                    for (var x = 0; x < m / 2; x++)
                    {
                        var t = w * data[k + x + m / 2];
                        var u = data[k + x];
                        data[k + x] = u + t;
                        data[k + x + m / 2] = u - t;
                        w *= wM;
                    }
                }
            }
        }
    }
}
