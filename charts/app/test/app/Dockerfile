# Stands in for an app in the e2e tests: it answers the probes on /health/startup, /health/ready and /health/live on the
# app's port, 5005.
FROM docker.io/library/busybox:1.37@sha256:aa0fa572d0630601cc88d8f42cd617c4703cef2448bef4a1dbfdcd7c64c39e8a
RUN mkdir -p /www/health && for check in startup ready live; do echo Healthy > /www/health/$check; done
EXPOSE 5005
# Stops on SIGTERM, as an app does. httpd as PID 1 would ignore it until the grace period ends.
CMD ["sh", "-c", "httpd -f -p 5005 -h /www & trap 'kill $!; exit 0' TERM; wait"]
