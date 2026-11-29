using System;
using System.IO;
using System.Linq;
using System.Linq.Expressions;
using System.Security.Cryptography.X509Certificates;
using System.Security.Cryptography;
using System.Text;

namespace Dilan.GrpcServiceDiscovery.Grpc
{
    /// <summary>
    /// Converts certificate private keys to the PEM text that Grpc.Core expects.
    /// netstandard 2.0 has no PEM export, so the PKCS#1 structure is encoded here by hand.
    /// </summary>
    public static class CertificateExtensions
    {
        /// <summary>
        /// Exports the RSA private key of a certificate as a PEM "RSA PRIVATE KEY" block (PKCS#1).
        /// </summary>
        /// <param name="cert">Certificate with an exportable RSA private key.</param>
        /// <returns>The PEM text.</returns>
        /// <exception cref="NotSupportedException">The certificate has no private key or it is not RSA.</exception>
        /// <exception cref="InvalidOperationException">The private key is not exportable.</exception>
        public static string ExportX509PrivateRsaKey(this X509Certificate2 cert)
        {
            if (!cert.HasPrivateKey)
            {
                throw new NotSupportedException($"The selected certificate with serial '{cert.SerialNumber}' does not contain a private key.");
            }

            RSAParameters parameters = ExportRsaParameters(cert);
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

        /// <summary>
        /// Gets the plain RSA parameters of an exportable private key.
        /// </summary>
        private static RSAParameters ExportRsaParameters(X509Certificate2 cert)
        {
            using (RSA rsa = cert.GetRSAPrivateKey() ??
                             throw new NotSupportedException("Only RSA certificates are supported."))
            {
                try
                {
                    return rsa.ExportParameters(true);
                }
                catch (CryptographicException e)
                {
                    var copyThroughPkcs8 = CopyThroughEncryptedPkcs8.Value;

                    if (copyThroughPkcs8 == null)
                        throw NotExportable(cert, e);

                    try
                    {
                        using (var copy = RSA.Create())
                        {
                            copyThroughPkcs8(rsa, copy, "temporary");
                            return copy.ExportParameters(true);
                        }
                    }
                    catch (CryptographicException inner)
                    {
                        throw NotExportable(cert, inner);
                    }
                }
            }
        }

        /// <summary>
        /// Builds the error shown when a private key cannot be exported.
        /// </summary>
        private static InvalidOperationException NotExportable(X509Certificate2 cert, Exception inner) =>
            new InvalidOperationException(
                $"The private key of certificate '{cert.Subject}' ({cert.Thumbprint}) is not exportable. " +
                "Create or import the certificate marking the private key as exportable. " +
                "On .NET Framework use the 'Microsoft Enhanced RSA and AES Cryptographic Provider'.", inner);

        /// <summary>
        /// Windows CNG keys usually allow encrypted export only. This copies such a key into a temporary one
        /// that can be read in plain. The needed methods exist in .NET Core 3.0 or newer but not in netstandard2.0,
        /// so they are bound at runtime. Null when the runtime does not have them.
        /// </summary>
        private static readonly Lazy<Action<RSA, RSA, string>> CopyThroughEncryptedPkcs8 =
            new Lazy<Action<RSA, RSA, string>>(BuildCopyThroughEncryptedPkcs8);

        /// <summary>
        /// Compiles the call "destination.ImportEncryptedPkcs8PrivateKey(source.ExportEncryptedPkcs8PrivateKey(...))".
        /// Expression trees are used because those methods take spans, which reflection cannot pass.
        /// </summary>
        private static Action<RSA, RSA, string> BuildCopyThroughEncryptedPkcs8()
        {
            var export = typeof(RSA).GetMethods().FirstOrDefault(m =>
                m.Name == "ExportEncryptedPkcs8PrivateKey" &&
                m.GetParameters().Length == 2 &&
                m.GetParameters()[0].ParameterType.ToString().Contains("System.Char"));
            var import = typeof(RSA).GetMethods().FirstOrDefault(m =>
                m.Name == "ImportEncryptedPkcs8PrivateKey" &&
                m.GetParameters().Length == 3 &&
                m.GetParameters()[0].ParameterType.ToString().Contains("System.Char"));

            if (export == null || import == null)
                return null;

            var pbeType = export.GetParameters()[1].ParameterType;
            var pbeConstructor = pbeType.GetConstructors()
                .First(c => c.GetParameters().Length == 3 && c.GetParameters()[1].ParameterType == typeof(HashAlgorithmName));
            var algorithmType = pbeConstructor.GetParameters()[0].ParameterType;

            var source = Expression.Parameter(typeof(RSA));
            var destination = Expression.Parameter(typeof(RSA));
            var password = Expression.Parameter(typeof(string));
            var bytesRead = Expression.Variable(typeof(int));

            var passwordSpanType = export.GetParameters()[0].ParameterType;
            var toChars = typeof(string).GetMethods()
                .First(m => m.Name == "op_Implicit" && m.ReturnType == passwordSpanType);
            var toBytes = import.GetParameters()[1].ParameterType.GetMethod("op_Implicit", new[] { typeof(byte[]) });

            var pbe = Expression.New(
                pbeConstructor,
                Expression.Constant(Enum.Parse(algorithmType, "Aes256Cbc"), algorithmType),
                Expression.Constant(HashAlgorithmName.SHA256),
                Expression.Constant(1));

            var exported = Expression.Call(source, export, Expression.Call(toChars, password), pbe);
            var body = Expression.Call(destination, import,
                Expression.Call(toChars, password),
                Expression.Call(toBytes, exported),
                bytesRead);

            return Expression
                .Lambda<Action<RSA, RSA, string>>(Expression.Block(new[] { bytesRead }, body), source, destination, password)
                .Compile();
        }

        /// <summary>
        /// Writes a DER INTEGER from an unsigned big endian number.
        /// </summary>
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
                // INTEGERs are signed: a leading zero keeps the number positive.
                // Big numbers (2048 bit keys) need a multi byte length.
                if (value[prefixZeros] > 0x7F)
                {
                    EncodeLength(stream, length + 1);
                    stream.Write((byte)0);
                }
                else
                {
                    EncodeLength(stream, length);
                }
                stream.Write(value, prefixZeros, length);
            }
        }

        /// <summary>
        /// Writes a DER length, using the long form for 128 or more.
        /// </summary>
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
