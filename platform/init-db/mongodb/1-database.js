// Usuários de privilégio mínimo (readWrite só no banco do serviço). As senhas vêm do ambiente do contêiner
// (platform/.env) e os usuários só são criados em volume novo; sem a senha, o usuário não é criado.
function createServiceUser(database, user, password, variable) {
    if (!password) {
        print(variable + " not set; " + user + " user was not created.");
        return;
    }
    db.getSiblingDB(database).createUser({
        user: user,
        pwd: password,
        roles: [{ role: "readWrite", db: database }]
    });
}

createServiceUser("IngestionReadDatabase", "ingestion_app", process.env.INGESTION_READ_DB_PASSWORD,
    "INGESTION_READ_DB_PASSWORD");
createServiceUser("RiskEvaluationDatabase", "risk_evaluation_app", process.env.RISK_EVALUATION_DB_PASSWORD,
    "RISK_EVALUATION_DB_PASSWORD");

// Audit & Compliance: papel com privilégio mínimo. Registros de auditoria são append-only
// (sem update/remove em auditRecords); exportações e arquivos temporários podem ser atualizados/removidos.
var auditDb = db.getSiblingDB("AuditComplianceDatabase");
var auditPassword = process.env.AUDIT_COMPLIANCE_DB_PASSWORD;

auditDb.createRole({
    role: "auditComplianceApp",
    privileges: [
        {
            resource: { db: "AuditComplianceDatabase", collection: "auditRecords" },
            actions: ["find", "insert", "createIndex", "listIndexes"]
        },
        {
            resource: { db: "AuditComplianceDatabase", collection: "auditExports" },
            actions: ["find", "insert", "update", "createIndex", "listIndexes"]
        },
        {
            resource: { db: "AuditComplianceDatabase", collection: "auditExportFiles.files" },
            actions: ["find", "insert", "remove", "createIndex", "listIndexes"]
        },
        {
            resource: { db: "AuditComplianceDatabase", collection: "auditExportFiles.chunks" },
            actions: ["find", "insert", "remove", "createIndex", "listIndexes"]
        }
    ],
    roles: []
});

if (auditPassword) {
    auditDb.createUser({
        user: "audit_compliance_app",
        pwd: auditPassword,
        roles: [{ role: "auditComplianceApp", db: "AuditComplianceDatabase" }]
    });
} else {
    print("AUDIT_COMPLIANCE_DB_PASSWORD not set; audit_compliance_app user was not created.");
}
