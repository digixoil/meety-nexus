#!/bin/sh
# Checks deploy/kubernetes without a cluster: the example is complete and fits the schemas of Kubernetes, its
# host names come from the settings, and Nexus Admin has a way in only through nexus-admin.yaml.
# Needs kubectl, kubeconform and the network for the schemas. Runs in CI in the image alpine/k8s.
#
# Usage: sh ci/kubernetes-check.sh
set -eu

root="$(cd "$(dirname "$0")/.." && pwd)"
work="$(mktemp -d)"
trap 'rm -rf "$work"' EXIT
cp -R "$root/deploy/kubernetes" "$work/"
overlay="$work/kubernetes/overlays/example"
cp "$overlay/secrets.properties.example" "$overlay/secrets.properties"
crds='https://raw.githubusercontent.com/datreeio/CRDs-catalog/main/{{.Group}}/{{.ResourceKind}}_{{.ResourceAPIVersion}}.json'
failed=0
expect() { if [ "$2" = "$3" ]; then echo "ok    $1"; else echo "FAIL  $1: expected $2, got $3"; failed=1; fi; }
count() { grep -cE "$1" "$2" || true; }
# Besides the port of the container and the one of the Service.
ways_in() { echo "$(($(count '(name|port): admin$' "$work/$1.yaml") - 2))"; }

check() { # name
  if kubectl kustomize "$overlay" > "$work/$1.yaml" && kubeconform -strict -summary -kubernetes-version 1.33.0 -schema-location default -schema-location "$crds" "$work/$1.yaml"; then
    echo "ok    $1: complete, and fits the schemas"
  else echo "FAIL  $1"; failed=1; fi
  expect "$1: no placeholder is left" 0 "$(count 'NEXUS_HOST|NEXUS_ADMIN_HOST|INGRESS_NAMESPACE' "$work/$1.yaml")"
}

sed -i -e 's/nexus\.example\.com/users.example.org/; s/nexus-admin\.example\.com/admins.example.org/' "$overlay/config.properties"
sed -i 's/^    newTag: .*/    newTag: 9.9.9-check/' "$overlay/kustomization.yaml"
check example
expect "the address for users comes from the settings" 1 "$(count 'host: users.example.org$' "$work/example.yaml")"
expect "the address of Nexus Admin comes from the settings" 1 "$(count 'host: admins.example.org$' "$work/example.yaml")"
expect "the version comes from the overlay" 1 "$(count 'image: docker.io/russlank/meety-nexus:9.9.9-check$' "$work/example.yaml")"
expect "Nexus Admin has an Ingress and a rule for the network" 2 "$(ways_in example)"

# With the filter for addresses: what is commented out in nexus-admin.yaml.
sed -i -e 's/^  # \(annotations:\)/  \1/; s/^  #   \(traefik\.\)/    \1/' -e '/^# ---$/,$s/^# //' "$overlay/nexus-admin.yaml"
check with-filter
expect "the filter exists, and only the Ingress of Nexus Admin uses it" 2 "$(count 'name: nexus-admin-networks$|middlewares: meety-nexus-nexus-admin-networks@kubernetescrd$' "$work/with-filter.yaml")"

sed -i '/^  - nexus-admin.yaml$/d' "$overlay/kustomization.yaml"
check without-nexus-admin
expect "without nexus-admin.yaml there is no way in to Nexus Admin" 0 "$(ways_in without-nexus-admin)"

exit "$failed"
