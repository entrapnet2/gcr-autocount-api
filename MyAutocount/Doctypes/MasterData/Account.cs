using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System.Data.SqlClient;
using Nancy;
using static GCR_autocount_api.Utils;

namespace GCR_autocount_api.Doctypes.MasterData
{
    /// <summary>
    /// Chart of accounts (GLMast). Reads, plus POST /Account/add (Firm App, Dec 2026): a new ordinary
    /// GL account. Add never overwrites; there is no edit or delete call.
    /// AccType codes: CA/FA current-fixed assets, CL/LL liabilities, CP capital,
    /// RE retained earnings, SL/SA/OI income, CO cost of sales, EP expenses, AP/TX payables-tax.
    /// </summary>
    public class Account : AuthenticatedModule
    {
        const string DoctypeName = "Account";
        const string DatabaseTable = "GLMast";
        const string PrimaryKey = "AccNo";

        AutoCount.Data.DBSetting dbSetting;
        AutoCount.Authentication.UserSession userSession;

        public Account()
        {
            dbSetting = Auth.dbSetting;
            userSession = Auth.userSession;
            Run();
        }

        private void Run()
        {
            Get($"/{DoctypeName}/getAll", _ =>
            {
                try
                {
                    return Sql.GetAllFromSql(userSession, DatabaseTable, this.Request);
                }
                catch (Exception ex)
                {
                    Log(ex.ToString());
                    return Utils.ToErrorResponse(ex);
                }
            });

            Get($"/{DoctypeName}/getSingle/{{accNo}}", args =>
            {
                try
                {
                    return Sql.GetSingleFromSql(userSession, DatabaseTable, PrimaryKey, args.accNo);
                }
                catch (Exception ex)
                {
                    Log(ex.ToString());
                    return Utils.ToErrorResponse(ex);
                }
            });

            // POST /Account/add (Firm App, Dec 2026): a new ordinary GL account, e.g. a sub-account
            // under an existing parent. Refusals answer 400 (409 when the code already exists) with
            // {success=false, message}; nothing is saved unless every check passes.
            Post($"/{DoctypeName}/add", _ =>
            {
                try
                {
                    dynamic jsonData = Utils.ParseRequest(this.Request);
                    string accNo = Add(jsonData);
                    return Response.AsJson(new { success = true, accNo = accNo, message = $"{DoctypeName} added: {accNo}" });
                }
                catch (Exception ex)
                {
                    Log(ex.ToString());
                    if (ex.Message != null && ex.Message.Contains("Nothing was saved."))
                    {
                        var refused = (Response)Response.AsJson(new { success = false, message = ex.Message });
                        refused.StatusCode = ex.Message.Contains("already exists")
                            ? HttpStatusCode.Conflict
                            : HttpStatusCode.BadRequest;
                        return refused;
                    }
                    return Utils.ToErrorResponse(ex);
                }
            });

            Get($"/{DoctypeName}/count", _ =>
            {
                try
                {
                    return Sql.GetCountFromSql(userSession, DatabaseTable, this.Request);
                }
                catch (Exception ex)
                {
                    Log(ex.ToString());
                    Response response = ex.Message;
                    response.StatusCode = HttpStatusCode.InternalServerError;
                    return response;
                }
            });
        }

        /// <summary>
        /// Body: accNo (required, max 12), description (required, max 100), optional desc2,
        /// optional parentAccNo (must exist; the new account takes the parent's AccType), and accType
        /// (required when there is no parent). The new account is an ordinary one (SpecialAccType Normal):
        /// bank, cash, control and other special accounts stay in AutoCount's own Account Maintenance.
        /// </summary>
        private string Add(dynamic data)
        {
            if (!Auth.Login(userSession))
            {
                Log($"{DoctypeName} add error: Login failed");
                throw new Exception($"{DoctypeName} add error: Login failed");
            }
            try
            {
                string accNo = data.accNo == null ? "" : ((string)data.accNo).Trim();
                string description = data.description == null ? "" : ((string)data.description).Trim();
                string desc2 = data.desc2 == null ? "" : ((string)data.desc2).Trim();
                string parentAccNo = data.parentAccNo == null ? "" : ((string)data.parentAccNo).Trim();
                string accType = data.accType == null ? "" : ((string)data.accType).Trim().ToUpperInvariant();

                if (accNo.Length == 0 || description.Length == 0)
                    throw new Exception("accNo and description are required. Nothing was saved.");
                if (accNo.Length > 12)
                    throw new Exception("accNo is too long (max 12 characters). Nothing was saved.");
                if (description.Length > 100)
                    throw new Exception("description is too long (max 100 characters). Nothing was saved.");
                if (desc2.Length > 100)
                    throw new Exception("desc2 is too long (max 100 characters). Nothing was saved.");

                // never overwrite: a code already used (as an account, debtor or creditor) is refused
                System.Data.DataTable existing = userSession.DBSetting.GetDataTable(
                    "SELECT AccNo FROM GLMast WHERE AccNo = @code UNION SELECT AccNo FROM Debtor WHERE AccNo = @code " +
                    "UNION SELECT AccNo FROM Creditor WHERE AccNo = @code",
                    false, new object[] { new SqlParameter("code", accNo) });
                if (existing.Rows.Count > 0)
                    throw new Exception($"Account {accNo} already exists. Nothing was saved.");

                string parentCurrency = null;
                object parentCashFlow = null;
                if (parentAccNo.Length > 0)
                {
                    // a sub-account sits under an existing header account and takes its type (UI rules:
                    // no special type, not a debtor/creditor, and no postings yet)
                    System.Data.DataTable parent = userSession.DBSetting.GetDataTable(
                        "SELECT AccType, SpecialAccType, CurrencyCode, CashFlowCategory FROM GLMast WHERE AccNo = @acc", false,
                        new object[] { new SqlParameter("acc", parentAccNo) });
                    if (parent.Rows.Count == 0)
                        throw new Exception($"Parent account {parentAccNo} is not in this book. Nothing was saved.");
                    string special = parent.Rows[0]["SpecialAccType"] == DBNull.Value ? "" : parent.Rows[0]["SpecialAccType"].ToString();
                    System.Data.DataTable posted = userSession.DBSetting.GetDataTable(
                        "SELECT (SELECT COUNT(*) FROM Debtor WHERE AccNo = @acc) + (SELECT COUNT(*) FROM Creditor WHERE AccNo = @acc) " +
                        "+ (SELECT COUNT(*) FROM GLDTL WHERE AccNo = @acc) + (SELECT COUNT(*) FROM PBalance WHERE AccNo = @acc) " +
                        "+ (SELECT COUNT(*) FROM OBalance WHERE AccNo = @acc) + (SELECT COUNT(*) FROM OBDTL WHERE AccNo = @acc) AS n",
                        false, new object[] { new SqlParameter("acc", parentAccNo) });
                    if (special.Length > 0 || (posted.Rows.Count > 0 && Convert.ToInt32(posted.Rows[0][0]) > 0))
                        throw new Exception($"{parentAccNo} is not a parent (header) account - it is special, a debtor/creditor, or already has postings. Nothing was saved.");
                    accType = parent.Rows[0]["AccType"].ToString();
                    if (parent.Rows[0]["CurrencyCode"] != DBNull.Value)
                        parentCurrency = parent.Rows[0]["CurrencyCode"].ToString();
                    parentCashFlow = parent.Rows[0]["CashFlowCategory"];
                }
                else
                {
                    if (accType.Length == 0)
                        throw new Exception("accType is required when there is no parentAccNo. Nothing was saved.");
                    System.Data.DataTable typeRow = userSession.DBSetting.GetDataTable(
                        "SELECT COUNT(*) FROM AccType WHERE AccType = @t", false,
                        new object[] { new SqlParameter("t", accType) });
                    if (typeRow.Rows.Count == 0 || Convert.ToInt32(typeRow.Rows[0][0]) == 0)
                        throw new Exception($"accType {accType} is not defined in this book (AccType table). Nothing was saved.");
                }

                AutoCount.GL.AccountMaintenance.AccountCommand cmd =
                    AutoCount.GL.AccountMaintenance.AccountCommand.Create(userSession, userSession.DBSetting);
                if (cmd.IsAccountExists(accNo))
                    throw new Exception($"Account {accNo} already exists. Nothing was saved.");
                AutoCount.GL.AccountMaintenance.Account acc = cmd.NewAccount();
                acc.AccNo = accNo;
                acc.Description = description;
                acc.Desc2 = desc2.Length > 0 ? (object)desc2 : DBNull.Value;
                acc.ParentAccNo = parentAccNo.Length > 0 ? (object)parentAccNo : DBNull.Value;
                acc.AccType = accType;
                acc.SpecialAccType = AutoCount.GL.AccountMaintenance.SpecialAccType.Normal;
                if (!string.IsNullOrEmpty(parentCurrency))
                    acc.CurrencyCode = parentCurrency;
                if (parentCashFlow != null && parentCashFlow != DBNull.Value && parentCashFlow.ToString().Length > 0)
                    acc.CashFlowCategory = AutoCount.GL.AccountMaintenance.AccountCommand.ObjectToCashFlowCategory(parentCashFlow);
                try
                {
                    cmd.SaveAccount(userSession.DBSetting, acc);
                }
                catch (Exception ex) when (ex.GetType().Name == "PrimaryKeyException")
                {
                    throw new Exception($"Account {accNo} already exists. Nothing was saved.", ex);
                }

                if (!cmd.IsAccountExists(accNo))                   // read back
                    throw new Exception($"Account {accNo} was not found after saving.");
                Log($"{DoctypeName} added: {accNo} ({accType}{(parentAccNo.Length > 0 ? ", under " + parentAccNo : "")})");
                return accNo;
            }
            catch (Exception ex)
            {
                Log($"{DoctypeName} add error: {ex.Message}");
                if (ex.InnerException != null)
                    Log($"Inner exception: {ex.InnerException.Message}");
                throw;
            }
        }
    }
}
