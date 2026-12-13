using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using Google.Protobuf.Collections;

namespace Dilan.GrpcServiceDiscovery.Grpc
{
    /// <summary>
    /// Structure of service model.
    /// </summary>
    public class ServiceModel
    {
        /// <summary>
        /// Backing field of Id.
        /// </summary>
        private string _id;

        /// <summary>
        /// Backing field of ServiceName.
        /// </summary>
        private string _serviceName;

        /// <summary>
        /// Backing field of Port.
        /// </summary>
        private int _port;

        /// <summary>
        /// Backing field of Address.
        /// </summary>
        private string _address;

        /// <summary>
        /// Backing field of HealthState.
        /// </summary>
        private EnumServiceHealth _state;

        /// <summary>
        /// Backing field of StartTime.
        /// </summary>
        private DateTimeOffset _startTime;

        /// <summary>
        /// Backing field of LastRefreshTime.
        /// </summary>
        private DateTimeOffset _lastTime;

        /// <summary>
        /// Backing field of TimeoutTime.
        /// </summary>
        private DateTimeOffset _timeOutTime;

        /// <summary>
        /// Backing field of Metadata. Replaced, never modified in place.
        /// </summary>
        private Dictionary<string, string> _metadata;

        /// <summary>
        /// Backing field of Enabled.
        /// </summary>
        private bool _enabled = true;

        /// <summary>
        /// Backing field of Scope.
        /// </summary>
        private string _scope;

        /// <summary>
        /// Backing field of Principal.
        /// </summary>
        private bool _principal;

        /// <summary>
        /// Name of the registered service.
        /// </summary>
        public string Id
        {
            get => _id;
            set => UpdateDirty(value, ref _id);
        }

        /// <summary>
        /// Name of the registered service.
        /// </summary>
        public string ServiceName
        {
            get => _serviceName;
            set => UpdateDirty(value, ref _serviceName);
        }

        /// <summary>
        /// Port of the registered service.
        /// </summary>
        public int Port
        {
            get => _port;
            set => UpdateDirty(value, ref _port);
        }

        /// <summary>
        /// Address of the registered service.
        /// </summary>
        public string Address
        {
            get => _address;
            set => UpdateDirty(value, ref _address);
        }

        /// <summary>
        /// Service metadata.
        /// </summary>
        public Dictionary<string, string> Metadata 
        {
            get => _metadata;
            set
            {
                UpdateDirty(value, ref _metadata);
                ReadLoad(value);
            }
        }

        /// <summary>
        /// Instances this one cannot connect to: identifier and reason. Replaced, never modified in place.
        /// </summary>
        public IReadOnlyDictionary<string, string> Unreachable { get; private set; } = new Dictionary<string, string>();

        /// <summary>
        /// Takes the problems of the last registration.
        /// </summary>
        internal void UpdateUnreachable(ICollection<UnreachableReport> reports)
        {
            if (reports.Count == 0 && Unreachable.Count == 0)
                return;

            var updated = new Dictionary<string, string>();

            foreach (var report in reports.Take(UnreachableInstances.MaxReports))
                updated[ServerManagerLogic.GiveId(report.ServiceName, report.ServiceHost, report.ServicePort)] = report.Reason;

            Unreachable = updated;
            Dirty = true;
        }

        /// <summary>
        /// Relative capacity reported in the metadata (<see cref="LoadMetadataKeys.Weight"/>), from 1 to 10000.
        /// </summary>
        public int LoadWeight { get; private set; } = 1;

        /// <summary>
        /// Requests in progress reported in the metadata (<see cref="LoadMetadataKeys.ActiveRequests"/>), 0 when unknown.
        /// </summary>
        public int ActiveRequests { get; private set; }

        /// <summary>
        /// Response time in milliseconds reported in the metadata (<see cref="LoadMetadataKeys.ResponseTimeMs"/>), NaN when unknown.
        /// </summary>
        public double ResponseTimeMs { get; private set; } = double.NaN;

        /// <summary>
        /// CPU percent reported in the metadata (<see cref="LoadMetadataKeys.Cpu"/>), NaN when unknown.
        /// </summary>
        public double CpuUsage { get; private set; } = double.NaN;

        /// <summary>
        /// Times the load balancer has chosen this instance.
        /// </summary>
        public long Assignments => Interlocked.Read(ref _assignments);

        /// <summary>
        /// Times the load balancer has chosen this instance since it registered for the last time.
        /// The reported load does not include them yet.
        /// </summary>
        public int PendingAssignments => Volatile.Read(ref _pendingAssignments);

        /// <summary>
        /// Backing field of Assignments.
        /// </summary>
        private long _assignments;

        /// <summary>
        /// Backing field of PendingAssignments.
        /// </summary>
        private int _pendingAssignments;

        /// <summary>
        /// Counts one choice of the load balancer.
        /// </summary>
        internal void CountAssignment()
        {
            Interlocked.Increment(ref _assignments);
            Interlocked.Increment(ref _pendingAssignments);
        }

        /// <summary>
        /// Called when the instance reports its requests in progress: that report already includes the previous assignments.
        /// </summary>
        internal void ResetPendingAssignments()
        {
            Volatile.Write(ref _pendingAssignments, 0);
        }

        /// <summary>
        /// A new instance starts with the count of the least used one of its service, so it does not receive
        /// every request until it catches up with the instances that were already running.
        /// </summary>
        internal void StartPendingAssignments(int count)
        {
            Volatile.Write(ref _pendingAssignments, Math.Max(0, count));
        }
        
        /// <summary>
        /// Heath state of the service
        /// </summary>
        public EnumServiceHealth HealthState
        {
            get => _state;
            set => UpdateDirty(value, ref _state);
        }

        /// <summary>
        /// Stores the time of first registration.
        /// </summary>
        public DateTimeOffset StartTime
        {
            get => _startTime;
            set => UpdateDirty(value, ref _startTime);
        }

        /// <summary>
        /// Stores the time where last refresh was done.
        /// </summary>
        public DateTimeOffset LastRefreshTime
        {
            get => _lastTime;
            set => UpdateDirty(value, ref _lastTime);
        }

        /// <summary>
        /// Stores the time when service will be put to offline if not refreshed.
        /// </summary>
        public DateTimeOffset TimeoutTime 
        {
            get => _timeOutTime;
            set => UpdateDirty(value, ref _timeOutTime);
        }

        /// <summary>
        /// Stores the time when service will be put to offline if not refreshed.
        /// </summary>
        public bool Enabled 
        {
            get => _enabled;
            set => UpdateDirty(value, ref _enabled);
        }

        /// <summary>
        /// Gets or sets the scope of the service. Ths is the environment the services belong to.
        /// </summary>
        public string Scope 
        {
            get => _scope;
            set => UpdateDirty(value, ref _scope);
        }

        /// <summary>
        /// Gets or sets a variable indicating whether this service is considered principal.
        /// Principal indicates that this service is the first enabled service in the environment.
        /// Principal is only true for 1 service at a time. Principal flag is lost when service goes unhealthy.
        /// (Token passing pattern)
        /// </summary>
        public bool Principal 
        {
            get => _principal;
            set => UpdateDirty(value, ref _principal);
        }

        /// <summary>
        /// Gets the name of the token passing group.
        /// This name is in line of Principal. Only one service belonging to this group can be enabled as principal.
        /// </summary>
        /// <value>
        /// The name of the token passing group.
        /// </value>
        public string TokenPassingGroupName => $"{ServiceName}_{Scope}";

        /// <summary>
        /// True when a property is changed.
        /// </summary>
        public bool Dirty { get; set; }

        /// <summary>
        /// Updates value if it is different.
        /// And if so, sets dirty to true.
        /// </summary>
        /// <typeparam name="T"></typeparam>
        /// <param name="newValue"></param>
        /// <param name="originalValue"></param>
        private void UpdateDirty<T>(T newValue, ref T originalValue)
        {
            if (EqualityComparer<T>.Default.Equals(newValue, originalValue))
                return;

            originalValue = newValue;
            Dirty = true;
        }

        /// <summary>
        /// Updates the metadata.
        /// Check metadata for changes.
        /// If changes, set dirty to true.
        /// </summary>
        /// <param name="metadata"></param>
        public void UpdateMetadata(MapField<string, string> metadata)
        {
            var changed = _metadata == null ||
                          _metadata.Count != metadata.Count ||
                          metadata.Any(n => !_metadata.TryGetValue(n.Key, out var value) || value != n.Value);

            if (!changed)
                return;

            // A new dictionary instead of modifying the current one: other threads may be reading it.
            _metadata = metadata.ToDictionary(n => n.Key, n => n.Value);
            Dirty = true;
            ReadLoad(_metadata);
        }

        /// <summary>
        /// Reads the values used by the load balancer, once per metadata change instead of on every choice.
        /// </summary>
        private void ReadLoad(Dictionary<string, string> metadata)
        {
            LoadWeight = (int)Math.Min(LoadMetadataKeys.MaxWeight, Math.Max(1, ReadNumber(metadata, LoadMetadataKeys.Weight, 1)));
            ActiveRequests = (int)Math.Min(int.MaxValue, Math.Max(0, ReadNumber(metadata, LoadMetadataKeys.ActiveRequests, 0)));
            ResponseTimeMs = ReadNumber(metadata, LoadMetadataKeys.ResponseTimeMs, double.NaN);
            CpuUsage = ReadNumber(metadata, LoadMetadataKeys.Cpu, double.NaN);
        }

        /// <summary>
        /// Number of a metadata value. Accepts a percent sign and a decimal comma, because older clients
        /// format the Cpu with the culture of the machine.
        /// </summary>
        private static double ReadNumber(Dictionary<string, string> metadata, string key, double missing)
        {
            if (metadata == null || !metadata.TryGetValue(key, out var text) || string.IsNullOrWhiteSpace(text))
                return missing;

            text = text.Trim().TrimEnd('%').Replace(',', '.');

            return double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var value) &&
                   !double.IsNaN(value) && !double.IsInfinity(value)
                ? value
                : missing;
        }

        /// <summary>
        /// Converts model to ServiceDto.
        /// </summary>
        /// <returns></returns>
        public ServiceDto ToServiceDto()
        {
            var dto = new ServiceDto
            {
                ServiceHost = _address ?? string.Empty,
                ServiceName = _serviceName ?? string.Empty,
                ServicePort = _port,
                HealthState = _state,
                Scope = _scope ?? string.Empty,
                Principal = _principal
            };

            if (_metadata != null)
            {
                dto.Metadata.Add(_metadata);
            }

            return dto;
        }

        #region Overrides of Object

        /// <summary>Returns a string that represents the current object.</summary>
        /// <returns>A string that represents the current object.</returns>
        public override string ToString()
        {
            return $"[{Id}, Enabled={Enabled}, Principal={Principal}]";
        }

        #endregion
    }
}
