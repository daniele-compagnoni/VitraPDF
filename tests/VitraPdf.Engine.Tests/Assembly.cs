using Xunit.Sdk;
using Xunit.v3;

// PDFium is not thread-safe, and several tests use it in this process. The app keeps it to one
// thread per process, so here the tests run one at a time.
[assembly: Parallelization(Mode = ParallelMode.None)]
