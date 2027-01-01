# Stands in for an app in the e2e tests: it answers the probes on the app's port, 5005, on /health/startup, /health/ready
# and /health/live for runtime version 9, and on /health (through a redirect to /health/) for the versions before.
FROM docker.io/library/busybox:1.37@sha256:aa0fa572d0630601cc88d8f42cd617c4703cef2448bef4a1dbfdcd7c64c39e8a
RUN mkdir -p /www/health && for check in index.html startup ready live; do echo Healthy > /www/health/$check; done
EXPOSE 5005
# Stops on SIGTERM, as an app does. httpd as PID 1 would ignore it until the grace period ends.
CMD ["sh", "-c", "httpd -f -p 5005 -h /www & trap 'kill $!; exit 0' TERM; wait"]
