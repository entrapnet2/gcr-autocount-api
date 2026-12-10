using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using Nancy;
using Nancy.Extensions;
using Newtonsoft.Json;
using static GCR_autocount_api.Utils;

namespace GCR_autocount_api.Doctypes.Sales
{
    public class SalesInvoice : AuthenticatedModule
    {
        const string DoctypeName = "SalesInvoice";
        const string PrimaryKey = "DocNo";

        const string DatabaseTable = "vInvoice";
        const string DetailTable = "vInvoiceDetail";

        AutoCount.Data.DBSetting dbSetting;
        AutoCount.Authentication.UserSession userSession;

        private string FromWithSourceDoc
        {
            get
            {
                string dbName = dbSetting.DBName;
                return "[" + dbName + "].[dbo].[" + DatabaseTable + "] i " +
                    "CROSS APPLY (SELECT STUFF((SELECT DISTINCT ', ' + d.DocNo " +
                    "FROM [" + dbName + "].[dbo].[DocTransfer] dt " +
                    "INNER JOIN [" + dbName + "].[dbo].[vDeliveryOrder] d ON d.DocKey = dt.FromDocKey " +
                    "WHERE dt.ToDocKey = i.DocKey AND dt.FromDocType = 'DO' " +
                    "FOR XML PATH('')), 1, 2, '') AS SourceDocNos) src";
            }
        }

        public SalesInvoice()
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
                    Response response = GetAll(this.Request);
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

            Get($"/{DoctypeName}/getSingle/{{docNo}}", args =>
            {
                try
                {
                    Response response = GetSingle(args.docNo);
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

            Get($"/{DoctypeName}/getDetail/{{docNo}}", args =>
            {
                try
                {
                    Response response = GetSingleDetail(args.docNo);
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
                    Response response = Add(jsonData);
                    return response;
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
                    return Utils.ToErrorResponse(ex);
                }
            });

            Delete($"/{DoctypeName}/delete/{{docNo}}", args =>
            {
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
                    return Sql.GetCountFromSql(userSession, DatabaseTable, this.Request, FromWithSourceDoc);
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

        private string GetAll(Request request = null)
        {
            return Sql.GetAllFromSql(userSession, DatabaseTable, request, FromWithSourceDoc);
        }

        private string GetSingle(string docNo)
        {
            return Sql.GetSingleFromSql(userSession, DatabaseTable, PrimaryKey, docNo, FromWithSourceDoc);
        }

        private string GetSingleDetail(string docNo)
        {
            return Sql.GetSingleDetailFromSql(userSession, DatabaseTable, DetailTable, docNo);
        }

        /// <summary>
        /// Add one sales invoice. Answers JSON {success, docNo, message} like /CashBook/add.
        /// Optional header fields: docNo (omit = AutoCount numbers it), docNoFormatName, refNo, note,
        /// displayTerm (e.g. "30 DAYS", must exist in AutoCount's Terms). Per line: taxCode sent as
        /// null or "" = no tax; taxCode left out = the item's own tax code.
        /// </summary>
        private Response Add(dynamic data)
        {
            if (!Auth.Login(userSession))
            {
                Log($"{DoctypeName} add error: Login failed");
                return Response.AsJson(new { success = false, message = $"{DoctypeName} add error: Login failed" });
            }
            try
            {
                if (data.debtorCode == null || string.IsNullOrWhiteSpace(data.debtorCode.ToString()))
                    return BadRequest("debtorCode is required.");
                if (data.date == null)
                    return BadRequest("date (dd-MM-yyyy) is required.");
                if (data.detailList == null)
                    return BadRequest("detailList needs at least one line.");

                AutoCount.Invoicing.Sales.Invoice.InvoiceCommand cmd =
                    AutoCount.Invoicing.Sales.Invoice.InvoiceCommand.Create(userSession, userSession.DBSetting);
                AutoCount.Invoicing.Sales.Invoice.Invoice doc = cmd.AddNew();

                if (data.docNo != null && !string.IsNullOrEmpty(data.docNo.ToString()))
                    doc.DocNo = data.docNo.ToString();
                if (data.docNoFormatName != null && !string.IsNullOrEmpty(data.docNoFormatName.ToString()))
                    doc.DocNoFormatName = data.docNoFormatName.ToString();
                doc.DebtorCode = data.debtorCode.ToString();
                doc.DocDate = DateStringToDateTime(data.date.ToString());
                if (data.displayTerm != null && !string.IsNullOrEmpty(data.displayTerm.ToString()))
                    doc.DisplayTerm = data.displayTerm.ToString();
                if (data.description != null)
                    doc.Description = data.description.ToString();
                if (data.refNo != null)
                    doc.RefNo = data.refNo.ToString();
                if (data.note != null)
                    doc.Note = data.note.ToString();
                if (data.currencyRate != null)
                    doc.CurrencyRate = decimal.Parse(data.currencyRate.ToString());
                if (data.agent != null)
                    doc.Agent = data.agent.ToString();
                if (data.shipInfo != null)
                    doc.ShipInfo = data.shipInfo;

                int lines = 0;
                foreach (dynamic detailObject in data.detailList)
                {
                    AutoCount.Invoicing.Sales.Invoice.InvoiceDetail detail = doc.AddDetail();
                    lines++;
                    if (detailObject.accNo != null)
                        detail.AccNo = detailObject.accNo.ToString();
                    if (detailObject.itemCode != null)
                        detail.ItemCode = detailObject.itemCode.ToString();
                    if (detailObject.description != null)
                        detail.Description = detailObject.description.ToString();
                    else if (detailObject.itemCode == null && detailObject.accNo == null)
                        detail.Description = "Particulars";
                    if (detailObject.location != null)
                        detail.Location = detailObject.location.ToString();
                    if (detailObject.project != null)
                        detail.ProjNo = detailObject.project.ToString();
                    else if (detailObject.projNo != null)
                        detail.ProjNo = detailObject.projNo.ToString();
                    if (detailObject.department != null)
                        detail.DeptNo = detailObject.department.ToString();
                    else if (detailObject.deptNo != null)
                        detail.DeptNo = detailObject.deptNo.ToString();
                    if (detailObject.uom != null)
                        detail.UOM = detailObject.uom.ToString();
                    if (detailObject.quantity != null)
                        detail.Qty = decimal.Parse(detailObject.quantity.ToString());
                    if (detailObject.unitPrice != null)
                        detail.UnitPrice = decimal.Parse(detailObject.unitPrice.ToString());
                    if (detailObject.discount != null)
                        detail.Discount = detailObject.discount.ToString();
                    if (detailObject.amount != null)
                        detail.SubTotal = decimal.Parse(detailObject.amount.ToString());
                    // Tax code LAST: setting the item or account fills its default tax code.
                    // Sent as null or "" = no tax (never "": no TaxCode "" exists); left out = item default.
                    if (HasKey(detailObject, "taxCode"))
                    {
                        string tax = detailObject.taxCode == null ? "" : detailObject.taxCode.ToString().Trim();
                        detail.TaxCode = tax.Length == 0 ? null : tax;
                    }
                }
                if (lines == 0)
                    return BadRequest("detailList needs at least one line.");

                doc.Save();
                Log($"{DoctypeName} added: {doc.DocNo}");
                return Response.AsJson(new { success = true, docNo = doc.DocNo, message = $"{DoctypeName} added: {doc.DocNo}" });
            }
            catch (Exception ex)
            {
                Log($"{DoctypeName} add error: {ex.Message}");
                return Utils.ToErrorResponse(ex);
            }
        }

        private Response BadRequest(string message)
        {
            var response = (Response)Response.AsJson(new { success = false, message = message + " Nothing was saved." });
            response.StatusCode = HttpStatusCode.BadRequest;
            return response;
        }

        private static bool HasKey(dynamic obj, string key)
        {
            var j = obj as Newtonsoft.Json.Linq.JObject;
            if (j != null) return j.ContainsKey(key);
            var d = obj as IDictionary<string, object>;
            return d != null && d.ContainsKey(key);
        }

        private string Edit(dynamic data)
        {
            if (Auth.Login(userSession))
            {
                string docNo = data.docNo;

                AutoCount.Invoicing.Sales.Invoice.InvoiceCommand cmd =
                    AutoCount.Invoicing.Sales.Invoice.InvoiceCommand.Create(userSession, userSession.DBSetting);
                AutoCount.Invoicing.Sales.Invoice.Invoice doc = cmd.Edit(docNo);

                doc.DebtorCode = data.debtorCode;
                doc.DocDate = DateStringToDateTime(data.date.ToString());

                if (data.description != null)
                    doc.Description = data.description.ToString();

                if (data.currencyRate != null)
                    doc.CurrencyRate = decimal.Parse(data.currencyRate.ToString());

                if (data.agent != null)
                    doc.Agent = data.agent.ToString();

                if (data.shipInfo != null)
                    doc.ShipInfo = data.shipInfo;

                if (data.detailList != null)
                {
                    dynamic detailList = data.detailList;

                    doc.ClearDetails();

                    foreach (dynamic detailObject in detailList)
                    {
                        AutoCount.Invoicing.Sales.Invoice.InvoiceDetail detail = doc.AddDetail();

                        if (detailObject.accNo != null)
                            detail.AccNo = detailObject.accNo.ToString();

                        if (detailObject.itemCode != null)
                            detail.ItemCode = detailObject.itemCode.ToString();

                        if (detailObject.description != null)
                            detail.Description = detailObject.description.ToString();
                        else if (detailObject.itemCode == null && detailObject.accNo == null)
                            detail.Description = "Particulars";

                        if (detailObject.location != null)
                            detail.Location = detailObject.location.ToString();

                        if (detailObject.project != null)
                            detail.ProjNo = detailObject.project.ToString();

                        if (detailObject.department != null)
                            detail.DeptNo = detailObject.department.ToString();

                        if (detailObject.uom != null)
                            detail.UOM = detailObject.uom.ToString();

                        if (detailObject.quantity != null)
                            detail.Qty = decimal.Parse(detailObject.quantity.ToString());

                        if (detailObject.unitPrice != null)
                            detail.UnitPrice = decimal.Parse(detailObject.unitPrice.ToString());

                        if (detailObject.discount != null)
                            detail.Discount = detailObject.discount.ToString();

                        if (detailObject.amount != null)
                            detail.SubTotal = decimal.Parse(detailObject.amount.ToString());

                        if (detailObject.taxCode != null)
                            detail.TaxCode = detailObject.taxCode.ToString();
                    }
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
                AutoCount.Invoicing.Sales.Invoice.InvoiceCommand cmd =
                    AutoCount.Invoicing.Sales.Invoice.InvoiceCommand.Create(userSession, userSession.DBSetting);

                cmd.Delete(docNo);
                Log($"{DoctypeName} deleted: {docNo}");

                return $"{DoctypeName} deleted: {docNo}";
            }
            Log($"{DoctypeName} delete error: Login failed");
            return $"{DoctypeName} delete error: Login failed";
        }
    }
}
