using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Threading.Tasks;
using Grpc.Core;

namespace Dilan.GrpcServiceDiscovery.Grpc
{
    /// <summary>
    /// Decisions about instances that a client cannot connect to.
    /// </summary>
    internal static class Reachability
    {
        /// <summary>
        /// Removes the instances a client cannot connect to.
        /// </summary>
        /// <param name="candidates">Available instances.</param>
        /// <param name="excluded">Identifiers of the instances the client cannot connect to.</param>
        /// <param name="strategy">Load balancing strategy.</param>
        /// <param name="none">True when there is no alternative. Then all the candidates are returned: trying one
        /// that failed is better than nothing, and it is how the client finds out that the network works again.</param>
        public static IReadOnlyList<ServiceModel> Filter(
            IReadOnlyList<ServiceModel> candidates, ICollection<string> excluded, LoadBalancingStrategy strategy, out bool none)
        {
            none = false;

            if (excluded.Count == 0 || candidates.Count == 0)
                return candidates;

            var ids = new HashSet<string>(excluded, StringComparer.Ordinal);
            var reachable = candidates.Where(n => !ids.Contains(n.Id)).ToList();

            if (reachable.Count == candidates.Count)
                return candidates;

            // Active - passive: a client with network problems must not start using a passive instance
            // while the others use the active one.
            none = reachable.Count == 0 ||
                   (strategy == LoadBalancingStrategy.Principal && candidates.Any(n => n.Principal) && !reachable.Any(n => n.Principal));

            return none ? candidates : reachable;
        }

        /// <summary>
        /// True when an exception means that the connection was not established, so the request was not attended
        /// and can be sent to another instance.
        /// </summary>
        public static bool IsConnectionFailure(Exception exception)
        {
            for (var e = exception; e != null; e = e.InnerException)
            {
                switch (e)
                {
                    case SocketException socket:
                        return IsConnectionFailure(socket.SocketErrorCode);
                    case AuthenticationException _:
                        return true;
                    case RpcException rpc:
                        // Unavailable is also the answer when the connection is lost while the service works on the request.
                        return rpc.StatusCode == StatusCode.Unavailable &&
                               (IsConnectionFailure(rpc.Status.DebugException) ||
                                rpc.Status.Detail.IndexOf("failed to connect", StringComparison.OrdinalIgnoreCase) >= 0);
                    case WebException web when web.Status == WebExceptionStatus.ConnectFailure ||
                                               web.Status == WebExceptionStatus.NameResolutionFailure ||
                                               web.Status == WebExceptionStatus.TrustFailure ||
                                               web.Status == WebExceptionStatus.SecureChannelFailure:
                        return true;
                }
            }

            return false;
        }

        /// <summary>
        /// True when an exception may be caused by a firewall that discards the packets, or by a slow service.
        /// </summary>
        public static bool IsTimeout(Exception exception)
        {
            for (var e = exception; e != null; e = e.InnerException)
            {
                if (e is TimeoutException || e is OperationCanceledException ||
                    (e is SocketException socket && socket.SocketErrorCode == SocketError.TimedOut) ||
                    (e is RpcException rpc && rpc.StatusCode == StatusCode.DeadlineExceeded) ||
                    (e is WebException web && web.Status == WebExceptionStatus.Timeout))
                    return true;
            }

            return false;
        }

        /// <summary>
        /// Tries to open a TCP connection. Returns null if it works, or the reason why it does not.
        /// </summary>
        public static async Task<string> Test(string host, int port, TimeSpan timeout)
        {
            var tcp = new TcpClient();

            try
            {
                var connecting = tcp.ConnectAsync(host, port);

                if (await Task.WhenAny(connecting, Task.Delay(timeout)).ConfigureAwait(false) == connecting)
                {
                    await connecting.ConfigureAwait(false);
                    return null;
                }

                // It ends with an error when the socket is closed, and nobody is waiting for it.
                _ = connecting.ContinueWith(n => n.Exception, TaskContinuationOptions.OnlyOnFaulted);
                return $"No answer in {timeout.TotalSeconds:0.#} s.";
            }
            catch (Exception e) when (e is SocketException || e is ArgumentException || e is IOException)
            {
                return e.Message;
            }
            finally
            {
                tcp.Close();
            }
        }

        /// <summary>
        /// Errors that happen while connecting. The others, such as a reset, can happen after sending the request.
        /// </summary>
        private static bool IsConnectionFailure(SocketError error)
        {
            switch (error)
            {
                case SocketError.AccessDenied:
                case SocketError.AddressNotAvailable:
                case SocketError.ConnectionRefused:
                case SocketError.HostDown:
                case SocketError.HostNotFound:
                case SocketError.HostUnreachable:
                case SocketError.NetworkDown:
                case SocketError.NetworkUnreachable:
                case SocketError.NoData:
                case SocketError.TryAgain:
                    return true;
                default:
                    return false;
            }
        }
    }
}
