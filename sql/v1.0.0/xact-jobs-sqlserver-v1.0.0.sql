-- ============================
-- Table storing scheduled jobs
-- ============================

-- The hosts whose workers may claim the job (null: any host), and the ones that must not (null: none): lowercase host ids,
-- each with a separator before and after it (see XactJobBase.HostsAllowed). Retries keep them. At most 2000 characters each.
ALTER TABLE [XactJobs].[Job] ADD
  [HostsAllowed] nvarchar(2000) NULL,
  [HostsForbidden] nvarchar(2000) NULL;

-- ===============================
-- Table storing execution history
-- ===============================

-- The hosts the job was set to run on, or not to, as in the job table.
ALTER TABLE [XactJobs].[JobHistory] ADD
  [HostsAllowed] nvarchar(2000) NULL,
  [HostsForbidden] nvarchar(2000) NULL;

-- ============================
-- Table storing recurring jobs
-- ============================

-- The hosts whose workers may claim the job's runs, and the ones that must not, as in the job table (each run gets them).
-- Part of the definition: a change makes a new version.
ALTER TABLE [XactJobs].[JobPeriodic] ADD
  [HostsAllowed] nvarchar(2000) NULL,
  [HostsForbidden] nvarchar(2000) NULL;
