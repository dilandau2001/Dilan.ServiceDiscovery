using System;
using System.IO;
using System.Security.Cryptography.X509Certificates;
using System.Security.Cryptography;
using System.Text;

namespace Dilan.GrpcServiceDiscovery.Grpc
{
    /// <summary>
    /// 
    /// </summary>
    public static class CertificateExtensions
    {
        /// <summary>
        /// 
        /// </summary>
        /// <param name="cert"></param>
        /// <returns></returns>
        /// <exception cref="NotSupportedException"></exception>
        public static string ExportX509PrivateRsaKey(this X509Certificate2 cert)
        {
            if (!cert.HasPrivateKey)
            {
                throw new NotSupportedException($"The selected certificate with serial '{cert.SerialNumber}' does not contain a private key.");
            }

            RSA rsa = cert.GetRSAPrivateKey();

            // Known issue: Not able to pass this point when certificate comes from file.
            RSAParameters parameters = rsa.ExportParameters(true);
            StringBuilder sb = new StringBuilder();

            using (MemoryStream stream = new MemoryStream())
            {
                BinaryWriter writer = new BinaryWriter(stream);
                writer.Write((byte)0x30); // SEQUENCE

                using (MemoryStream innerStream = new MemoryStream())
                {
                    BinaryWriter innerWriter = new BinaryWriter(innerStream);
                    EncodeIntegerBigEndian(innerWriter, new byte[] { 0x00 }); // Version
                    EncodeIntegerBigEndian(innerWriter, parameters.Modulus);
                    EncodeIntegerBigEndian(innerWriter, parameters.Exponent);
                    EncodeIntegerBigEndian(innerWriter, parameters.D);
                    EncodeIntegerBigEndian(innerWriter, parameters.P);
                    EncodeIntegerBigEndian(innerWriter, parameters.Q);
                    EncodeIntegerBigEndian(innerWriter, parameters.DP);
                    EncodeIntegerBigEndian(innerWriter, parameters.DQ);
                    EncodeIntegerBigEndian(innerWriter, parameters.InverseQ);
                    int length = (int)innerStream.Length;
                    EncodeLength(writer, length);
                    writer.Write(innerStream.GetBuffer(), 0, length);
                }

                char[] base64 = Convert.ToBase64String(stream.GetBuffer(), 0, (int)stream.Length).ToCharArray();
                string stringBase64 = new string(base64);
                sb.AppendLine("-----BEGIN RSA PRIVATE KEY-----");

                // Output as Base64 with lines chopped at 64 characters
                for (int i = 0; i < base64.Length; i += 64)
                {
                    string substring = stringBase64.Substring(i, Math.Min(64, base64.Length - i));
                    sb.AppendLine(substring);
                }

                sb.AppendLine("-----END RSA PRIVATE KEY-----");
            }

            return sb.ToString();
        }

        private static void EncodeIntegerBigEndian(BinaryWriter stream, byte[] value)
        {
            stream.Write((byte)0x02); // INTEGER
            int prefixZeros = 0;
            while (prefixZeros < value.Length && value[prefixZeros] == 0)
            {
                prefixZeros++;
            }

            if (prefixZeros == value.Length)
            {
                stream.Write((byte)1);
                stream.Write((byte)0);
            }
            else
            {
                int length = value.Length - prefixZeros;
                if (value[prefixZeros] > 0x7F)
                {
                    stream.Write((byte)(length + 1));
                    stream.Write((byte)0);
                }
                else
                {
                    stream.Write((byte)length);
                }
                stream.Write(value, prefixZeros, length);
            }
        }

        private static void EncodeLength(BinaryWriter writer, int length)
        {
            if (length < 0x80)
            {
                writer.Write((byte)length);
            }
            else if (length < 0x100)
            {
                writer.Write((byte)0x81);
                writer.Write((byte)length);
            }
            else
            {
                writer.Write((byte)0x82);
                writer.Write((byte)(length >> 8));
                writer.Write((byte)(length & 0xff));
            }
        }
    }

}
