using Xunit;

// The PostgreSQL integration tests share one disposable database, and the check-in and registration
// writes run at SERIALIZABLE. PostgreSQL takes a relation-level predicate lock for a sequential scan,
// so while the test tables are small two accounts' transactions running at the same time abort each
// other with 40001 ("could not serialize access ... among transactions"). Run the suite's tests one
// at a time so a single run never has two of those transactions open at once; a single test that
// deliberately exercises internal concurrency still runs its own tasks in parallel. The switch is per
// run: two suite processes overlapping against the same database still contend, so the process-level
// lease in IntegrationDatabaseLease makes a second run wait instead of failing with a random 40001.
[assembly: CollectionBehavior(DisableTestParallelization = true)]
