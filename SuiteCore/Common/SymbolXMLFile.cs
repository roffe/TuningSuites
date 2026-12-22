using System;
using System.Collections.Generic;
using System.Linq;
using NLog;
using System.IO;
using System.Data;
using System.Xml;

namespace CommonSuite
{
    public class SymbolXMLFile
    {
        private readonly static Logger logger = LogManager.GetCurrentClassLogger();

        /// <summary>The name of a descriptor's rows, the bin it was saved for; "" when it has no rows or isn't XML.</summary>
        public static string GetFileDescriptionFromFile(string file)
        {
            try
            {
                using XmlReader r = XmlReader.Create(file);
                r.MoveToContent();
                while (r.Read())
                    if (r.NodeType == XmlNodeType.Element) return XmlConvert.DecodeName(r.LocalName);
            }
            catch (Exception E)
            {
                logger.Debug(E);
            }
            return string.Empty;
        }

        public static void SaveAdditionalSymbols(string filename, SymbolCollection collection)
        {
            using (DataTable dt = new DataTable(Path.GetFileNameWithoutExtension(filename)))
            {
                dt.Columns.Add("SYMBOLNAME");
                dt.Columns.Add("SYMBOLNUMBER", Type.GetType("System.Int32"));
                dt.Columns.Add("FLASHADDRESS", Type.GetType("System.Int32"));
                dt.Columns.Add("DESCRIPTION");

                string xmlfilename = Path.Combine(Path.GetDirectoryName(filename), Path.GetFileNameWithoutExtension(filename) + ".xml");
                foreach (SymbolHelper sh in collection)
                {
                    if (sh.Userdescription != "")
                    {
                        // a name swapped into Varname goes back under its placeholder; T8's placeholder is one less than Symbol_number
                        if (sh.UserdescriptionIsName && sh.Userdescription.StartsWith("Symbolnumber "))
                        {
                            dt.Rows.Add(sh.Userdescription, sh.Symbol_number, sh.Flash_start_address, sh.Varname);
                        }
                        else
                        {
                            dt.Rows.Add(sh.Varname, sh.Symbol_number, sh.Flash_start_address, sh.Userdescription);
                        }
                    }
                }
                // written aside and moved over: the program closing mid-write leaves the old descriptor, not half a new one
                string tmp = xmlfilename + ".tmp";
                dt.WriteXml(tmp);
                File.Move(tmp, xmlfilename, true);
            }
        }
    }
}
