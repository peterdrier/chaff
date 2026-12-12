# Chaff dogfood

This small consumer assembly builds labeled examples of all seventeen rules. See
`PositiveExamples.cs` and `SplitType.cs` and `Partial.Other.cs` files for expected diagnostics,
and `NegativeExamples.cs` for nearby code that should stay quiet. `FrameworkStubs.cs`
contains just the API shapes needed for the testing and logging examples.

Open the project in an IDE to see suggestions or capture a compiler diagnostic log:

```sh
dotnet build tests/Chaff.Dogfood --no-incremental -p:ErrorLog=dogfood.sarif
```

Look for `SLOP0001` through `SLOP0017` in the dogfood project's log. The example
configuration opts into the two disabled rules, SLOP0013 and SLOP0014, at suggestion
severity. The solution test run also builds this assembly. The tests verify which example files report every rule and check that no rule offers an automatic edit.

