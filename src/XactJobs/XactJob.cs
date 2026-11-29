// Copyright (c) 2025 XactJobs
// Licensed under the MIT License. See LICENSE in the repository root.

using System.Linq.Expressions;
using Microsoft.EntityFrameworkCore;
using XactJobs.Annotations;
using XactJobs.Internal;

namespace XactJobs
{
    public class XactJob: XactJobBase
    {
        public DateTime? LeasedUntil { get; init; }
        /// <summary>The worker holding the job. A concurrency token: deleting the row checks it.</summary>
        public Guid? Leaser { get; internal set; }

        // Not mapped: the context the job was added to by the API, so that continuations can be added to it before it's saved.
        internal DbContext? AddedTo { get; set; }

        // Not mapped: added to a batch with JobBatch(), as opposed to getting its own batch when a continuation was added to it.
        internal bool IsBatchMember { get; set; }

        public XactJob(long id,
                       DateTime scheduledAt,
                       string typeName,
                       string methodName,
                       string methodArgs,
                       string queue,
                       string? periodicJobId = null,
                       string? cronExpression = null,
                       int? periodicJobVersion = null,
                       int errorCount = 0,
                       Guid? leaser = null,
                       DateTime? leasedUntil = null)
            : base(id,
                   scheduledAt,
                   typeName,
                   methodName,
                   methodArgs,
                   queue,
                   periodicJobId,
                   cronExpression,
                   periodicJobVersion,
                   errorCount)
        {
            Leaser = leaser;
            LeasedUntil = leasedUntil;
        }

        /// <summary>
        /// Adds a continuation: a job that starts when this job is finished, if <paramref name="when"/> is met.
        /// It's saved with SaveChanges, together with this job, which can't be saved yet: its row can't be changed later.
        /// Returns the continuation, which can have continuations of its own.
        /// </summary>
        public XactJob ContinueWith([InstantHandle] Expression<Action> jobExpression, XactJobContinuation when = XactJobContinuation.OnSuccess, string? queue = null)
        {
            return XactJobContinuations.ContinueJob(this, jobExpression, when, queue);
        }

        /// <inheritdoc cref="ContinueWith(Expression{Action}, XactJobContinuation, string?)"/>
        public XactJob ContinueWith<T>([InstantHandle] Expression<Action<T>> jobExpression, XactJobContinuation when = XactJobContinuation.OnSuccess, string? queue = null)
        {
            return XactJobContinuations.ContinueJob(this, jobExpression, when, queue);
        }

        /// <inheritdoc cref="ContinueWith(Expression{Action}, XactJobContinuation, string?)"/>
        public XactJob ContinueWith([InstantHandle] Expression<Func<Task>> jobExpression, XactJobContinuation when = XactJobContinuation.OnSuccess, string? queue = null)
        {
            return XactJobContinuations.ContinueJob(this, jobExpression, when, queue);
        }

        /// <inheritdoc cref="ContinueWith(Expression{Action}, XactJobContinuation, string?)"/>
        public XactJob ContinueWith<T>([InstantHandle] Expression<Func<T, Task>> jobExpression, XactJobContinuation when = XactJobContinuation.OnSuccess, string? queue = null)
        {
            return XactJobContinuations.ContinueJob(this, jobExpression, when, queue);
        }

        /// <summary>
        /// Only the workers of these hosts may claim the job: the host ids of their processes (<see cref="XactJobsOptions{TDbContext}.HostId"/>,
        /// by default the machine name), compared without case. Replaces the hosts set before. Until one of them runs the job's queue,
        /// the job waits. Retries keep the hosts.
        /// Only before the job is saved, as with <see cref="ContinueWith(Expression{Action}, XactJobContinuation, string?)"/>; a continuation
        /// has its own hosts. Returns this job.
        /// </summary>
        public XactJob OnHosts(IEnumerable<string> hostIds)
        {
            var list = XactJobHosts.ToList(hostIds, nameof(hostIds));

            CheckCanSetHosts();

            AssignHosts(list, HostsForbidden);

            return this;
        }

        /// <inheritdoc cref="OnHosts(IEnumerable{string})"/>
        public XactJob OnHosts(params string[] hostIds) => OnHosts((IEnumerable<string>)hostIds);

        /// <summary>
        /// The workers of these hosts must not claim the job: the host ids of their processes (<see cref="XactJobsOptions{TDbContext}.HostId"/>,
        /// by default the machine name), compared without case. Replaces the hosts set before. With <see cref="OnHosts(IEnumerable{string})"/>,
        /// a host must be allowed and not forbidden. Retries keep the hosts.
        /// Only before the job is saved, as with <see cref="ContinueWith(Expression{Action}, XactJobContinuation, string?)"/>; a continuation
        /// has its own hosts. Returns this job.
        /// </summary>
        public XactJob NotOnHosts(IEnumerable<string> hostIds)
        {
            var list = XactJobHosts.ToList(hostIds, nameof(hostIds));

            CheckCanSetHosts();

            AssignHosts(HostsAllowed, list);

            return this;
        }

        /// <inheritdoc cref="NotOnHosts(IEnumerable{string})"/>
        public XactJob NotOnHosts(params string[] hostIds) => NotOnHosts((IEnumerable<string>)hostIds);

        private void CheckCanSetHosts()
        {
            if (AddedTo == null || !XactJobContinuations.IsAdded(AddedTo, this))
            {
                throw new InvalidOperationException(
                    "The hosts can only be set on a job that was just added with JobEnqueue, JobScheduleAt, JobScheduleIn or ContinueWith, " +
                    "or to a batch, and isn't saved yet: a saved job can't be changed.");
            }
        }
    }
} 