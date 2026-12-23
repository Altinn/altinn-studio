# Domain model tests

Cases for rules that both the [.NET](../dotnet/Altinn.Studio.Common/src/Domain) and the [Go](../go/domain) domain
model implement, such as which values are app names and service owner
codes, and which repositories hold apps. Both models' tests check against the same
files, so the two can't drift apart without a test failing. The Go tests are in this folder, and the .NET tests link
the files.
