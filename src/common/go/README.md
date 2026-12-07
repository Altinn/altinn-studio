# Shared Go code

Code that Go services share: the domain model in [domain](domain), and the OpenTelemetry setup and attribute names
that make them all report telemetry the same way.

A service's own metrics and attributes stay in the service.
