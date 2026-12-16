{{/* vim: set filetype=mustache: */}}
{{/*
Expand the name of the chart.
*/}}
{{- define "name" -}}
{{- default .Chart.Name .Values.nameOverride | trunc 63 | trimSuffix "-" -}}
{{- end -}}

{{/*
Create a default fully qualified app name.
We truncate at 63 chars because some Kubernetes name fields are limited to this (by the DNS naming spec).
*/}}
{{- define "fullname" -}}
{{- $name := default .Chart.Name .Values.nameOverride -}}
{{- printf "%s-%s" .Release.Name $name | trunc 63 | trimSuffix "-" -}}
{{- end -}}

{{/*
Create a default fully qualified deployment name.
We truncate at 63 chars because some Kubernetes name fields are limited to this (by the DNS naming spec).
*/}}
{{- define "deploymentname" -}}
{{- $name := default .Chart.Name .Values.nameOverride -}}
{{- printf "%s-%s-v2" .Release.Name $name | trunc 63 | trimSuffix "-" -}}
{{- end -}}

{{/*
Name of the ServiceAccount the app runs as: serviceAccountName when set, otherwise the app's own.
*/}}
{{- define "serviceaccountname" -}}
{{- .Values.serviceAccountName | default (include "fullname" .) -}}
{{- end -}}

{{/*
The HorizontalPodAutoscaler's behavior from autoscaling.behavior, without the keys autoscaling/v2 does not declare.
helm-controller installs a new release with server-side apply, which rejects such a key. A release Helm 3 installed
keeps client-side apply, where the API server drops it. So an app whose values had such a key ran for years, and then
failed to install in a new cluster. The chart drops the key, so the app scales as it did before. The value of a key the
API declares stays as it is, so a value of the wrong type fails as it did before.
*/}}
{{- define "hpabehavior" -}}
{{- $behavior := . -}}
{{- if kindIs "map" $behavior -}}
{{- $behavior = pick $behavior "scaleUp" "scaleDown" -}}
{{- range $direction, $rules := $behavior -}}
{{- if kindIs "map" $rules -}}
{{- $rules = pick $rules "policies" "selectPolicy" "stabilizationWindowSeconds" "tolerance" -}}
{{- if kindIs "slice" $rules.policies -}}
{{- $policies := list -}}
{{- range $policy := $rules.policies -}}
{{- if kindIs "map" $policy -}}
{{- $policy = pick $policy "type" "value" "periodSeconds" -}}
{{- end -}}
{{- $policies = append $policies $policy -}}
{{- end -}}
{{- $_ := set $rules "policies" $policies -}}
{{- end -}}
{{- $_ := set $behavior $direction $rules -}}
{{- end -}}
{{- end -}}
{{- end -}}
{{- toYaml $behavior -}}
{{- end -}}
