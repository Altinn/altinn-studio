# Stands in for an app in the e2e tests: it answers the probes on /health on the app's port, 5005.
FROM docker.io/library/busybox:1.37@sha256:66a6306db78bf2dbf3487f293aa8d6990d8e506fdffab9cc43fe422becf886e4
RUN mkdir -p /www && echo Healthy > /www/health
EXPOSE 5005
CMD ["httpd", "-f", "-p", "5005", "-h", "/www"]
