# Stands in for an app in the e2e tests: it answers the probes on the app's port, 5005, on /health/startup, /health/ready
# and /health/live for runtime version 9, and on /health (through a redirect to /health/) for the versions before.
FROM docker.io/library/busybox:1.38@sha256:60b3536cdae28c42a469bc8291dbedbf721fee7507b4ddb0f6e1b8a79e88e339
RUN mkdir -p /www/health && for check in index.html startup ready live; do echo Healthy > /www/health/$check; done
EXPOSE 5005
# Stops on SIGTERM, as an app does. httpd as PID 1 would ignore it until the grace period ends.
CMD ["sh", "-c", "httpd -f -p 5005 -h /www & trap 'kill $!; exit 0' TERM; wait"]
