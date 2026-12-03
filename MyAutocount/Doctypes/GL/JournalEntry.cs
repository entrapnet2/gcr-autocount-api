using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using Nancy;
using Nancy.Extensions;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using static GCR_autocount_api.Utils;

namespace GCR_autocount_api.Doctypes.GL
{
    public class JournalEntry : AuthenticatedModule
    {
        const string DoctypeName = "JournalEntry";
        const string PrimaryKey = "DocNo";

        const string DatabaseTable = "vJournalEntry";
        const string DetailTable = "vJournalEntryDetail";

        AutoCount.Data.DBSetting dbSetting;
        AutoCount.Authentication.UserSession userSession;

        public JournalEntry()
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

            Get($"/{DoctypeName}/getSingle/{{docNo}}", args =>
            {
                try
                {
                    Response response = Sql.GetSingleFromSql(userSession, DatabaseTable, PrimaryKey, args.docNo);
                    return response;
                }
                catch (Exception ex)
                {
                    Log(ex.ToString());
                    Response response = ex.Message;
                    response.StatusCode = HttpStatusCode.InternalServerError;
                    return response;
                }
            });

            Get($"/{DoctypeName}/getDetail/{{docNo}}", args => {
                try
                {
                    Response response = Sql.GetSingleDetailFromSql(userSession, DatabaseTable, DetailTable, args.docNo);
                    return response;
                }
                catch (Exception ex)
                {
                    Log(ex.ToString());
                    Response response = ex.Message;
                    response.StatusCode = HttpStatusCode.InternalServerError;
                    return response;
                }
            });

            Post($"/{DoctypeName}/add", args =>
            {
                try
                {
                    dynamic jsonData = Utils.ParseRequest(this.Request);
                    return Add(jsonData);
                }
                catch (Exception ex)
                {
                    Log(ex.ToString());
                    return Utils.ToErrorResponse(ex);
                }
            });

            Put($"/{DoctypeName}/edit", args =>
            {
                try
                {
                    dynamic jsonData = Utils.ParseRequest(this.Request);
                    Response response = Edit(jsonData);
                    response.StatusCode = HttpStatusCode.OK;
                    return response;
                }
                catch (Exception ex)
                {
                    Log(ex.ToString());
                    Response response = ex.Message;
                    response.StatusCode = HttpStatusCode.InternalServerError;
                    return response;
                }
            });

            Delete($"/{DoctypeName}/delete/{{docNo}}", args => {
                try
                {
                    Response response = Delete(args.docNo);
                    return response;
                }
                catch (Exception ex)
                {
                    Log(ex.ToString());
                    Response response = ex.Message;
                    response.StatusCode = HttpStatusCode.InternalServerError;
                    return response;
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
        /// Reads an optional field accepting two spellings, e.g. projNo/project.
        /// Empty or whitespace counts as missing (so docNo:"" lets AutoCount number).
        /// </summary>
        private static string Pick(dynamic data, string a, string b)
        {
            try { if (data[a] != null && !string.IsNullOrEmpty(data[a].ToString())) return data[a].ToString(); }
            catch { }
            if (b == null) return null;
            try { if (data[b] != null && !string.IsNullOrEmpty(data[b].ToString())) return data[b].ToString(); }
            catch { }
            return null;
        }

        /// <summary>
        /// NULL / missing / "" / whitespace taxCode all mean "no tax" (NULL in
        /// JEDTL, which is nullable). Never pass "" to the SDK: FK_JEDTL_TaxCode
        /// rejects it since no TaxCode "" exists. Never skip the assignment:
        /// setting AccNo auto-fills TaxCode from the account default, so omitting
        /// it keeps the wrong default. Same rule as CashBook in 1.0.13.
        /// </summary>
        private static string ResolveTaxCode(dynamic d)
        {
            try
            {
                object tok = null;
                try { tok = d.taxCode; } catch { return null; }
                if (tok == null) return null;
                var jt = tok as JToken;
                if (jt != null)
                {
                    if (jt.Type == JTokenType.Null) return null;
                    var s = jt.ToString();
                    if (string.IsNullOrWhiteSpace(s)) return null;
                    return s.Trim();
                }
                var s2 = tok.ToString();
                if (string.IsNullOrWhiteSpace(s2)) return null;
                return s2.Trim();
            }
            catch { return null; }
        }

        private static decimal ParseAmount(object tok)
        {
            if (tok == null) return 0m;
            var jt = tok as JToken;
            if (jt != null && (jt.Type == JTokenType.Null || jt.Type == JTokenType.None)) return 0m;
            string s = jt != null ? jt.ToString() : tok.ToString();
            if (string.IsNullOrWhiteSpace(s)) return 0m;
            return decimal.Parse(s.Trim());
        }

        private object BadRequest(string message)
        {
            var response = (Response)Response.AsJson(new { success = false, message = message });
            response.StatusCode = HttpStatusCode.BadRequest;
            return response;
        }

        private object Add(dynamic data)
        {
            if (!Auth.Login(userSession))
            {
                Log($"{DoctypeName} add error: Login failed");
                return Response.AsJson(new { success = false, message = $"{DoctypeName} add error: Login failed" });
            }
            try
            {
                string dateStr = Pick(data, JournalEntryConstants.DocDate, JournalEntryConstants.Date);
                if (string.IsNullOrWhiteSpace(dateStr))
                    return BadRequest("docDate is required (dd-MM-yyyy).");
                DateTime docDate;
                try { docDate = DateStringToDateTime(dateStr.Trim()); }
                catch { return BadRequest("docDate must be dd-MM-yyyy."); }

                dynamic detailList = null;
                try { detailList = data[JournalEntryConstants.DetailList]; } catch { detailList = null; }
                if (detailList == null)
                    return BadRequest("detailList is required with at least 2 lines.");
                var lines = new System.Collections.Generic.List<dynamic>();
                try { foreach (dynamic l in detailList) lines.Add(l); }
                catch { return BadRequest("detailList must be an array with at least 2 lines."); }
                if (lines.Count < 2)
                    return BadRequest("A journal needs at least 2 lines.");

                var parsed = new System.Collections.Generic.List<object[]>();
                decimal totalDR = 0m, totalCR = 0m;
                int seq = 0;
                foreach (dynamic line in lines)
                {
                    seq++;
                    string accNo = Pick(line, JournalEntryConstants.AccNo, null);
                    if (string.IsNullOrWhiteSpace(accNo))
                        return BadRequest($"Line {seq}: accNo is required.");
                    decimal dr, cr;
                    try
                    {
                        object drTok = null, crTok = null;
                        try { drTok = line[JournalEntryConstants.Debit]; } catch { }
                        try { crTok = line[JournalEntryConstants.Credit]; } catch { }
                        dr = ParseAmount(drTok);
                        cr = ParseAmount(crTok);
                    }
                    catch { return BadRequest($"Line {seq}: debit/credit must be numbers."); }
                    bool isDebit = dr > 0 && cr == 0;
                    bool isCredit = cr > 0 && dr == 0;
                    if (!isDebit && !isCredit)
                        return BadRequest($"Line {seq}: each line must be a debit OR a credit (one positive amount, the other zero).");
                    totalDR += dr;
                    totalCR += cr;
                    string desc = Pick(line, JournalEntryConstants.Description, null);
                    parsed.Add(new object[] { accNo.Trim(), desc, dr, cr, ResolveTaxCode(line), Pick(line, JournalEntryConstants.ProjNo, JournalEntryConstants.Project), Pick(line, JournalEntryConstants.DeptNo, JournalEntryConstants.Department) });
                }
                if (totalDR != totalCR)
                    return BadRequest($"Debits ({totalDR}) must equal credits ({totalCR}).");

                AutoCount.GL.JournalEntry.JournalEntryCommand cmd =
                    AutoCount.GL.JournalEntry.JournalEntryCommand.Create(userSession, userSession.DBSetting);
                // Balance is enforced on the journal totals (debits == credits);
                // lines may carry different projects, so don't require per-project balance.
                cmd.AllowNotBalanceByProjectDepartment = true;
                AutoCount.GL.JournalEntry.JournalEntry doc = cmd.AddNew();

                string docNoOpt = Pick(data, JournalEntryConstants.DocNo, null);
                if (!string.IsNullOrWhiteSpace(docNoOpt))
                    doc.DocNo = docNoOpt.Trim();
                string formatOpt = Pick(data, JournalEntryConstants.DocNoFormatName, null);
                if (!string.IsNullOrWhiteSpace(formatOpt))
                    doc.DocNoFormatName = formatOpt.Trim();
                doc.DocDate = docDate;
                string headerDesc = Pick(data, JournalEntryConstants.Description, null);
                if (headerDesc != null) doc.Description = headerDesc;

                foreach (object[] p in parsed)
                {
                    AutoCount.GL.JournalEntry.JournalEntryDetail detail = doc.AddDetail();
                    detail.AccNo = (string)p[0];
                    if ((string)p[1] != null) detail.Description = (string)p[1];
                    // Set ONLY the nonzero side: the SDK clears the other side
                    // on change (exclusive debit XOR credit), so assigning
                    // both — even with 0 — wipes the first and the journal
                    // never balances. Validation above guarantees one side > 0.
                    if ((decimal)p[2] > 0) detail.DR = (decimal)p[2];
                    else detail.CR = (decimal)p[3];
                    detail.TaxCode = (string)p[4];
                    if ((string)p[5] != null) detail.ProjNo = ((string)p[5]).Trim();
                    if ((string)p[6] != null) detail.DeptNo = ((string)p[6]).Trim();
                }

                doc.Save();
                Log($"{DoctypeName} added: {doc.DocNo}");

                return Response.AsJson(new { success = true, docNo = doc.DocNo, message = $"{DoctypeName} added: {doc.DocNo}" });
            }
            catch (Exception ex)
            {
                Log($"{DoctypeName} add error: {ex.Message}");
                throw;
            }
        }

        private string Edit(dynamic data)
        {
            if (Auth.Login(userSession))
            {
                string docNo = data[JournalEntryConstants.DocNo];

                AutoCount.GL.JournalEntry.JournalEntryCommand cmd =
                    AutoCount.GL.JournalEntry.JournalEntryCommand.Create(userSession, userSession.DBSetting);
                AutoCount.GL.JournalEntry.JournalEntry doc = cmd.Edit(docNo);

                doc.DocDate = DateStringToDateTime(data[JournalEntryConstants.DocDate].ToString());
                if (((JObject)data).ContainsKey(JournalEntryConstants.Description) && data[JournalEntryConstants.Description] != null) doc.Description = data[JournalEntryConstants.Description];

                dynamic detailList = data[JournalEntryConstants.DetailList];

                doc.ClearDetails();

                foreach (dynamic detailObject in detailList)
                {
                    AutoCount.GL.JournalEntry.JournalEntryDetail detail = doc.AddDetail();
                    detail.AccNo = detailObject[JournalEntryConstants.AccNo].ToString();
                    if (((JObject)detailObject).ContainsKey(JournalEntryConstants.Description) && detailObject[JournalEntryConstants.Description] != null) detail.Description = detailObject[JournalEntryConstants.Description].ToString();
                    detail.DR = decimal.Parse(detailObject[JournalEntryConstants.Debit].ToString());
                    detail.CR = decimal.Parse(detailObject[JournalEntryConstants.Credit].ToString());
                }

                doc.Save();
                Log($"{DoctypeName} edited: {docNo}");

                return $"{DoctypeName} edited: {docNo}";
            }
            Log($"{DoctypeName} edit error: Login failed");
            return $"{DoctypeName} edit error: Login failed";
        }

        private string Delete(string docNo)
        {
            if (Auth.Login(userSession))
            {
                AutoCount.GL.JournalEntry.JournalEntryCommand cmd =
                    AutoCount.GL.JournalEntry.JournalEntryCommand.Create(userSession, userSession.DBSetting);

                cmd.Delete(docNo);
                Log($"{DoctypeName} deleted: {docNo}");

                return $"{DoctypeName} deleted: {docNo}";
            }
            Log($"{DoctypeName} delete error: Login failed");
            return $"{DoctypeName} delete error: Login failed";
        }
    }

    internal static class JournalEntryConstants
    {
        internal static string DocNo { get; } = "docNo";
        internal static string DocNoFormatName { get; } = "docNoFormatName";
        internal static string DocDate { get; } = "docDate";
        internal static string Date { get; } = "date";
        internal static string Description { get; } = "description";
        internal static string DetailList { get; } = "detailList";
        internal static string AccNo { get; } = "accNo";
        internal static string Debit { get; } = "debit";
        internal static string Credit { get; } = "credit";
        internal static string TaxCode { get; } = "taxCode";
        internal static string ProjNo { get; } = "projNo";
        internal static string Project { get; } = "project";
        internal static string DeptNo { get; } = "deptNo";
        internal static string Department { get; } = "department";
    }
}
