#!/bin/bash
# TLS do Kafka no compose (ADR-0021): uma CA local e o certificado do broker, criados uma vez e reaproveitados.
#
#   /ca-key  (volume kafka-ca-key, só este container)  chave privada da CA
#   /ca      (volume kafka-ca, montado só leitura nos clientes)  ca.crt, a CA que os clientes usam para validar o broker
#   /broker  (volume kafka-broker-tls, só o broker)  broker.pem (chave PKCS#8 + certificado + CA) e o próprio ca.crt
#
# O certificado do broker vale para os nomes kafka (rede interna) e localhost (listener do host). É reemitido quando
# faltar, quando a CA mudar ou quando faltarem menos de 30 dias para expirar. Para trocar a CA, apague os três volumes
# (docs/operations/secret-rotation.md). Nenhuma chave é impressa.
set -euo pipefail
umask 077

ca_key=/ca-key/ca.key
ca_crt=/ca/ca.crt
broker=/broker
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
CNF

if [ ! -s "$ca_key" ] || [ ! -s "$ca_crt" ]; then
  openssl req -x509 -config "$work/openssl.cnf" -newkey rsa:3072 -nodes -sha256 -days 3650 \
    -keyout "$ca_key" -out "$ca_crt" 2>/dev/null
  rm -f "$broker/broker.pem" "$broker/ca.crt"
  echo "kafka-certs-init: CA criada"
fi

if [ ! -s "$broker/broker.pem" ] || ! cmp -s "$ca_crt" "$broker/ca.crt" \
  || ! openssl x509 -checkend "$renew_before" -noout -in "$broker/broker.pem" >/dev/null; then
  openssl req -new -config "$work/openssl.cnf" -subj "/CN=kafka" -newkey rsa:3072 -nodes -sha256 \
    -keyout "$work/key.pem" -out "$work/broker.csr" 2>/dev/null
  openssl x509 -req -sha256 -days 825 -in "$work/broker.csr" -CA "$ca_crt" -CAkey "$ca_key" -CAcreateserial \
    -CAserial "$work/ca.srl" -extfile "$work/openssl.cnf" -extensions broker_ext -out "$work/cert.pem" 2>/dev/null
  openssl verify -CAfile "$ca_crt" "$work/cert.pem" >/dev/null
  # Kafka lê um keystore PEM com a chave em PKCS#8 seguida da cadeia de certificados.
  openssl pkcs8 -topk8 -nocrypt -in "$work/key.pem" -out "$work/key.pk8"
  cat "$work/key.pk8" "$work/cert.pem" "$ca_crt" > "$broker/broker.pem"
  cp "$ca_crt" "$broker/ca.crt"
  echo "kafka-certs-init: certificado do broker emitido"
fi

# O broker roda como appuser (uid 1000); os serviços .NET só leem o ca.crt.
chown -R 1000:1000 "$broker"
chmod 700 "$broker"
chmod 600 "$broker"/*
chmod 755 /ca
chmod 644 "$ca_crt"
echo "kafka-certs-init: certificado do broker válido até $(openssl x509 -enddate -noout -in "$broker/broker.pem" | cut -d= -f2)"
