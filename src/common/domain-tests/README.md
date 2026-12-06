# Domain model tests

Cases for rules of the domain model that both the [.NET](../dotnet/Altinn.Studio.Common/src/Domain) and the
[Go](../go/domain) model implement, such as which values are app names and service owner codes. Both test suites read
the same files, so the two implementations can't drift apart without a test failing.
