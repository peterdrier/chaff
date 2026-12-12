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

                // A statement handles it.
                try { stop(); } catch { Console.WriteLine("stop failed"); }
                try { stop(); } catch (Exception) { throw; }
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
