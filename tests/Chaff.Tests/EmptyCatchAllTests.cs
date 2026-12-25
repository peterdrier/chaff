using Microsoft.CodeAnalysis.CSharp.Testing;
using Microsoft.CodeAnalysis.Testing;
using Xunit;

namespace Chaff.Tests;

public class EmptyCatchAllTests
{
    [Fact]
    public Task EmptyBareAndExceptionCatches_AreFlagged() => Test(
        """
        using System;
        using System.IO;

        public class Listener
        {
            public void Stop(Action stop)
            {
                try { stop(); } [|catch|] { }
                try { stop(); } [|catch|] (Exception) { }
                try { stop(); } [|catch|] (Exception ex) { }
                try { stop(); } [|catch|] (System.Exception) { }

                try { stop(); }
                // This note is separated from the handler.

                [|catch|] { }

                try { stop(); }
                catch (OperationCanceledException) { }
                [|catch|] (Exception)
                {
                }

                try { stop(); }
                finally { }

                Action lambda = () => { try { stop(); } [|catch|] { } };

                // An empty statement is still an empty body.
                try { stop(); } [|catch|] { ; }

                // A bare return or a discarded exception handles nothing.
                try { stop(); } [|catch|] { return; }
                try { stop(); } [|catch|] (Exception ex) { _ = ex; }
                try { stop(); } [|catch|] (Exception ex) { _ = ex; return; }

                // An always-true filter filters nothing; SystemException is nearly everything.
                try { stop(); } [|catch|] when (true) { }
                try { stop(); } [|catch|] (Exception) when (true) { }
                try { stop(); } [|catch|] (SystemException) { }
            }
        }
        """).RunAsync();

    [Fact]
    public Task SpecificFilteredCommentedOrNonEmptyCatches_AreKept() => Test(
        """
        using System;
        using System.IO;

        public class Exception2 : Exception { }

        public class Listener
        {
            public void Stop(Action stop)
            {
                // Specific exception types are often deliberate.
                try { stop(); } catch (IOException) { }
                try { stop(); } catch (OperationCanceledException) { }
                try { stop(); } catch (Exception2) { }

                // A filter says which failures are expected.
                try { stop(); } catch (Exception ex) when (ex is IOException) { }
                try { stop(); } catch when (Environment.HasShutdownStarted) { }

                // A comment explains the swallow.
                try { stop(); } catch { /* best effort */ }
                try { stop(); } catch { ; // best effort
                }
                try { stop(); } catch (Exception) { /* ignored */ }
                try { stop(); }
                catch
                {
                    // Silently fail: nothing useful to show the user.
                }
                try { stop(); } catch { } // The listener may already be stopped.
                try { stop(); }
                // Shutdown races are expected here.
                catch { }

                // A directive or disabled text: not empty in every build.
                try { stop(); }
                catch
                {
        #if DEBUG
                    Console.WriteLine("stop failed");
        #endif
                }

                // A commented return or discard explains the swallow.
                try { stop(); } catch { return; /* shutting down */ }
                try { stop(); } catch (Exception ex) { _ = ex; // observed
                }

                // These do something.
                try { stop(); } catch (Exception) { _ = Environment.TickCount; }
                try { stop(); } catch (Exception ex) { var _ = 0; _ = ex.HResult; }
                Exception last = null;
                try { stop(); } catch (Exception ex) { last = ex; }

                // A statement handles it.
                try { stop(); } catch { Console.WriteLine("stop failed"); }
                try { stop(); } catch (Exception) { throw; }
            }
        }
        """).RunAsync();

    [Fact]
    public Task ReturningAValueOrStoringInARealUnderscore_IsKept() => Test(
        """
        using System;

        public class Listener
        {
            private Exception _;

            public bool Stop(Action stop)
            {
                try { stop(); } catch { return false; }
                try { stop(); } catch (Exception ex) { _ = ex; }
                return true;
            }
        }
        """).RunAsync();

    [Fact]
    public Task UnresolvedCatchType_IsKept() => Test(
        """
        public class Listener
        {
            public void Stop()
            {
                try { } catch ({|CS0246:Missing|}) { }
            }
        }
        """).RunAsync();

    private static CSharpCodeFixTest<EmptyCatchAllAnalyzer, EmptyCodeFixProvider, DefaultVerifier> Test(string source) =>
        new() { TestCode = source };
}
