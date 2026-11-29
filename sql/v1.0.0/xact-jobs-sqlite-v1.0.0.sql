-- ============================
-- Table storing scheduled jobs
-- ============================

-- The hosts whose workers may claim the job (null: any host), and the ones that must not (null: none): lowercase host ids,
-- each with a separator before and after it (see XactJobBase.HostsAllowed). Retries keep them. At most 2000 characters each.
ALTER TABLE "xact_jobs_job" ADD COLUMN "hosts_allowed" TEXT NULL;
ALTER TABLE "xact_jobs_job" ADD COLUMN "hosts_forbidden" TEXT NULL;

-- ===============================
-- Table storing execution history
-- ===============================

-- The hosts the job was set to run on, or not to, as in the job table.
ALTER TABLE "xact_jobs_job_history" ADD COLUMN "hosts_allowed" TEXT NULL;
ALTER TABLE "xact_jobs_job_history" ADD COLUMN "hosts_forbidden" TEXT NULL;

-- ============================
-- Table storing recurring jobs
-- ============================

-- The hosts whose workers may claim the job's runs, and the ones that must not, as in the job table (each run gets them).
-- Part of the definition: a change makes a new version.
ALTER TABLE "xact_jobs_job_periodic" ADD COLUMN "hosts_allowed" TEXT NULL;
ALTER TABLE "xact_jobs_job_periodic" ADD COLUMN "hosts_forbidden" TEXT NULL;
