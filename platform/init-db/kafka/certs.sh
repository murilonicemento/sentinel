#!/bin/bash
# TLS do Kafka e do ZooKeeper no compose (ADR-0021): uma CA local e os certificados do broker e do ZooKeeper, criados
# uma vez e reaproveitados.
#
#   /ca-key     (volume kafka-ca-key, só este container)  chave privada da CA
#   /ca         (volume kafka-ca, montado só leitura nos clientes)  ca.crt, a CA que os clientes usam para validar
#   /broker     (volume kafka-broker-tls, só o broker)  broker.pem (chave PKCS#8 + certificado + CA) e o próprio ca.crt
#   /zookeeper  (volume zookeeper-tls, só o ZooKeeper)  zookeeper.pem, no mesmo formato, e o próprio ca.crt
#
# O certificado do broker vale para os nomes kafka (rede interna) e localhost (listener do host); o do ZooKeeper, para
# zookeeper. Cada um é reemitido quando faltar, quando a CA mudar ou quando faltarem menos de 30 dias para expirar. Para
# trocar a CA, apague os volumes kafka-ca-key, kafka-ca, kafka-broker-tls e zookeeper-tls
# (docs/operations/secret-rotation.md). Nenhuma chave é impressa.
set -euo pipefail
umask 077

ca_key=/ca-key/ca.key
ca_crt=/ca/ca.crt
renew_before=$((30 * 86400))

# Configuração própria do openssl: a padrão da imagem já acrescenta extensões, e uma extensão repetida invalida a CA.
work=$(mktemp -d)
trap 'rm -rf "$work"' EXIT
cat > "$work/openssl.cnf" <<'CNF'
[req]
prompt = no
distinguished_name = dn
x509_extensions = ca_ext

[dn]
CN = Sentinel local Kafka CA

[ca_ext]
basicConstraints = critical,CA:TRUE
keyUsage = critical,keyCertSign,cRLSign
subjectKeyIdentifier = hash

[broker_ext]
basicConstraints = critical,CA:FALSE
keyUsage = critical,digitalSignature,keyEncipherment
extendedKeyUsage = serverAuth,clientAuth
subjectAltName = DNS:kafka,DNS:localhost
subjectKeyIdentifier = hash
authorityKeyIdentifier = keyid

[zookeeper_ext]
basicConstraints = critical,CA:FALSE
keyUsage = critical,digitalSignature,keyEncipherment
extendedKeyUsage = serverAuth
subjectAltName = DNS:zookeeper
subjectKeyIdentifier = hash
authorityKeyIdentifier = keyid
CNF

if [ ! -s "$ca_key" ] || [ ! -s "$ca_crt" ]; then
  openssl req -x509 -config "$work/openssl.cnf" -newkey rsa:3072 -nodes -sha256 -days 3650 \
    -keyout "$ca_key" -out "$ca_crt" 2>/dev/null
  echo "kafka-certs-init: CA criada"
fi

# issue <diretório> <nome> <seção de extensões>: <diretório>/<nome>.pem e <diretório>/ca.crt, para o appuser (uid 1000),
# que roda o broker e o ZooKeeper.
issue() {
  local dir="$1" name="$2" extensions="$3"
  local pem="$dir/$name.pem"
  if [ ! -s "$pem" ] || ! cmp -s "$ca_crt" "$dir/ca.crt" \
    || ! openssl x509 -checkend "$renew_before" -noout -in "$pem" >/dev/null; then
    openssl req -new -config "$work/openssl.cnf" -subj "/CN=$name" -newkey rsa:3072 -nodes -sha256 \
      -keyout "$work/key.pem" -out "$work/$name.csr" 2>/dev/null
    openssl x509 -req -sha256 -days 825 -in "$work/$name.csr" -CA "$ca_crt" -CAkey "$ca_key" -CAcreateserial \
      -CAserial "$work/ca.srl" -extfile "$work/openssl.cnf" -extensions "$extensions" -out "$work/cert.pem" 2>/dev/null
    openssl verify -CAfile "$ca_crt" "$work/cert.pem" >/dev/null
    # Kafka e ZooKeeper leem um keystore PEM com a chave em PKCS#8 seguida da cadeia de certificados.
    openssl pkcs8 -topk8 -nocrypt -in "$work/key.pem" -out "$work/key.pk8"
    cat "$work/key.pk8" "$work/cert.pem" "$ca_crt" > "$pem"
    cp "$ca_crt" "$dir/ca.crt"
    rm -f "$work/key.pem" "$work/key.pk8"
    echo "kafka-certs-init: certificado $name emitido"
  fi
  chown -R 1000:1000 "$dir"
  chmod 700 "$dir"
  chmod 600 "$dir"/*
  echo "kafka-certs-init: certificado $name válido até $(openssl x509 -enddate -noout -in "$pem" | cut -d= -f2)"
}

issue /broker broker broker_ext
issue /zookeeper zookeeper zookeeper_ext

# Os serviços .NET, o kafka-init e o kafka-security-init só leem o ca.crt.
chmod 755 /ca
chmod 644 "$ca_crt"
