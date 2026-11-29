-- ============================
-- Table storing scheduled jobs
-- ============================

-- The hosts whose workers may claim the job (null: any host), and the ones that must not (null: none), as ;host-a;host-b;
-- (lowercase host ids between separators). Retries keep them. At most 2000 characters each.
ALTER TABLE "XACT_JOBS_JOB" ADD ("HOSTS_ALLOWED" NVARCHAR2(2000), "HOSTS_FORBIDDEN" NVARCHAR2(2000));

-- ===============================
-- Table storing execution history
-- ===============================

-- The hosts the job was set to run on, or not to, as in the job table.
ALTER TABLE "XACT_JOBS_JOB_HISTORY" ADD ("HOSTS_ALLOWED" NVARCHAR2(2000), "HOSTS_FORBIDDEN" NVARCHAR2(2000));
