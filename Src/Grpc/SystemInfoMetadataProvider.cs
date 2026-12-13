using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;

namespace Dilan.GrpcServiceDiscovery.Grpc
{
    /// <summary>
    /// Metadata providers that add basic information about the process running the client.
    /// </summary>
    public class SystemInfoMetadataProvider : IMetadataProvider
    {
        /// <summary>
        /// Cached values, the fixed ones are calculated once.
        /// </summary>
        private Dictionary<string, string> _metadata;

        /// <summary>
        /// Processor time at the previous call, to compute the cpu usage.
        /// </summary>
        private TimeSpan _previousProcessorTime;

        /// <summary>
        /// Moment of the previous call, default before the first one.
        /// </summary>
        private DateTime _time;

        #region Implementation of IMetadataProvider

        /// <summary>
        /// Calculate metadata and retrieve it.
        /// </summary>
        /// <returns></returns>
        public Dictionary<string, string> GetMetadata()
        {
            using (var p = Process.GetCurrentProcess())
            {
                return GetMetadata(p);
            }
        }

        /// <summary>
        /// Reads the values of a process.
        /// </summary>
        private Dictionary<string, string> GetMetadata(Process p)
        {
            if (_metadata == null)
            {  
                string cMyProcessName = p.ProcessName;
                

                _metadata = new Dictionary<string, string>
                {
                    { "StartTime", p.StartTime.ToString(CultureInfo.InvariantCulture)},
                    { "MachineName", Environment.MachineName },
                    { "UserName", Environment.UserName },
                    { "ProcessName", cMyProcessName }
                };
            }

            // Add consumed ram in Mb.
            double memory = p.PrivateMemorySize64 / (1024.0f * 1024.0f);
            string s = $"{memory:N2}";
            _metadata["MemoryMb"] = s;

            // Add consumed CPU since the previous call. The first call has nothing to compare with.
            var currentProcessorTime = p.TotalProcessorTime;
            var currentTime = DateTime.UtcNow;
            var totalPassed = (currentTime - _time).TotalMilliseconds;
            var cpu = 0.0;

            if (_time != default(DateTime) && totalPassed > 0)
            {
                var cpuUsed = (currentProcessorTime - _previousProcessorTime).TotalMilliseconds;
                cpu = cpuUsed * 100 / (Environment.ProcessorCount * totalPassed);
            }

            _metadata["Cpu"] = $"{cpu:N2}%";
            _previousProcessorTime = currentProcessorTime;
            _time = currentTime;

            return _metadata;
        }

        #endregion
    }
}
