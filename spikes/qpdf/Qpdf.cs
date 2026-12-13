using System.Runtime.InteropServices;

// Thin wrapper over the qpdf C API. Every call is followed by an error check,
// because object functions report failures only through qpdf_has_error.
internal sealed unsafe partial class Qpdf : IDisposable
{
    private const string Dll = "qpdf30";
    private nint _q;

    private Qpdf()
    {
        _q = qpdf_init();
        qpdf_silence_errors(_q);
        qpdf_set_suppress_warnings(_q, 1);
    }

    public static string Version => Text(qpdf_get_qpdf_version());

    public static Qpdf Open(string path, string? password = null)
    {
        var pdf = new Qpdf();
        var status = qpdf_read(pdf._q, path, password);
        if ((status & 2) != 0)
        {
            var message = pdf.TakeError();
            pdf.Dispose();
            throw new InvalidOperationException(message);
        }
        return pdf;
    }

    public static Qpdf Empty()
    {
        var pdf = new Qpdf();
        qpdf_empty_pdf(pdf._q);
        pdf.Check();
        return pdf;
    }

    public int Warnings()
    {
        int count = 0;
        while (qpdf_more_warnings(_q) != 0) { qpdf_next_warning(_q); count++; }
        return count;
    }

    // Pages
    public int PageCount => Checked(qpdf_get_num_pages(_q));
    public uint Page(int index) => Checked(qpdf_get_page_n(_q, (nuint)index));
    public void PushInheritedAttributes() { qpdf_push_inherited_attributes_to_page(_q); Check(); }
    public void AddPage(Qpdf from, uint page) { qpdf_add_page(_q, from._q, page, 0); Check(); }

    public void RemovePage(uint page) { qpdf_remove_page(_q, page); Check(); }

    public bool IsEncrypted => Checked(qpdf_is_encrypted(_q)) != 0;

    /// <summary>Turns every remaining reference to an object into null, so its content is not written.</summary>
    public void Erase(uint o) { qpdf_replace_object(_q, Id(o), Checked(qpdf_oh_get_generation(_q, o)), qpdf_oh_new_null(_q)); Check(); }

    // Objects
    public uint Root => Checked(qpdf_get_root(_q));
    public uint Trailer => Checked(qpdf_get_trailer(_q));
    public bool Has(uint dictionary, string key) => IsDictionary(dictionary) && Checked(qpdf_oh_has_key(_q, dictionary, key)) != 0;
    public uint Get(uint dictionary, string key) => Checked(qpdf_oh_get_key(_q, dictionary, key));
    public void Set(uint dictionary, string key, uint value) { qpdf_oh_replace_key(_q, dictionary, key, value); Check(); }
    public void Remove(uint dictionary, string key) { qpdf_oh_remove_key(_q, dictionary, key); Check(); }
    public bool IsDictionary(uint o) => Checked(qpdf_oh_is_dictionary(_q, o)) != 0;
    public bool IsArray(uint o) => Checked(qpdf_oh_is_array(_q, o)) != 0;
    public bool IsName(uint o) => Checked(qpdf_oh_is_name(_q, o)) != 0;
    public bool IsString(uint o) => Checked(qpdf_oh_is_string(_q, o)) != 0;
    public int Count(uint array) => Checked(qpdf_oh_get_array_n_items(_q, array));
    public uint Item(uint array, int index) => Checked(qpdf_oh_get_array_item(_q, array, index));
    public void Append(uint array, uint item) { qpdf_oh_append_item(_q, array, item); Check(); }
    public long Int(uint o) => Checked(qpdf_oh_get_int_value(_q, o));
    public string Name(uint o) => Text(qpdf_oh_get_name(_q, o));
    public string Utf8(uint o) => Text(qpdf_oh_get_utf8_value(_q, o));
    public string Unparse(uint o) => Text(qpdf_oh_unparse_resolved(_q, o));
    public int Id(uint o) => Checked(qpdf_oh_get_object_id(_q, o));
    public uint NewInt(long value) => qpdf_oh_new_integer(_q, value);
    public uint NewName(string value) => qpdf_oh_new_name(_q, value);
    public uint NewText(string value) => qpdf_oh_new_unicode_string(_q, value);
    public uint NewArray() => qpdf_oh_new_array(_q);
    public uint NewDictionary() => qpdf_oh_new_dictionary(_q);
    public uint Parse(string source) => Checked(qpdf_oh_parse(_q, source));
    public uint Indirect(uint o) => Checked(qpdf_make_indirect_object(_q, o));

    public uint NewStream(byte[] data)
    {
        var stream = Checked(qpdf_oh_new_stream(_q));
        fixed (byte* bytes = data)
            qpdf_oh_replace_stream_data(_q, stream, bytes, (nuint)data.Length, qpdf_oh_new_null(_q), qpdf_oh_new_null(_q));
        Check();
        return stream;
    }

    public uint StreamDictionary(uint stream) => Checked(qpdf_oh_get_dict(_q, stream));

    public byte[] StreamData(uint stream)
    {
        byte* buffer;
        nuint length;
        qpdf_oh_get_stream_data(_q, stream, 3 /* decode all */, null, &buffer, &length);
        Check();
        var data = new ReadOnlySpan<byte>(buffer, (int)length).ToArray();
        qpdf_oh_free_buffer(&buffer);
        return data;
    }

    /// <summary>AES-256 encryption, if a password is given, is set between init and write.</summary>
    public void Save(string path, string? password = null, bool preserveStreams = false)
    {
        qpdf_init_write(_q, path);
        Check();
        if (password is not null)
            qpdf_set_r6_encryption_parameters2(_q, password, "owner-" + password, 1, 1, 1, 1, 1, 1, 0, 1);
        if (preserveStreams) qpdf_set_stream_data_mode(_q, 1 /* qpdf_s_preserve */);
        qpdf_write(_q);
        Check();
    }

    public void Dispose()
    {
        if (_q != 0) qpdf_cleanup(ref _q);
    }

    private T Checked<T>(T value)
    {
        Check();
        return value;
    }

    private void Check()
    {
        if (qpdf_has_error(_q) != 0) throw new InvalidOperationException(TakeError());
    }

    private string TakeError()
    {
        var error = qpdf_get_error(_q);
        return error == 0 ? "unknown qpdf error" : Text(qpdf_get_error_full_text(_q, error));
    }

    private static string Text(nint pointer) => Marshal.PtrToStringUTF8(pointer) ?? "";

    [LibraryImport(Dll)] private static partial nint qpdf_get_qpdf_version();
    [LibraryImport(Dll)] private static partial nint qpdf_init();
    [LibraryImport(Dll)] private static partial void qpdf_cleanup(ref nint q);
    [LibraryImport(Dll)] private static partial void qpdf_silence_errors(nint q);
    [LibraryImport(Dll)] private static partial void qpdf_set_suppress_warnings(nint q, int value);
    [LibraryImport(Dll)] private static partial int qpdf_has_error(nint q);
    [LibraryImport(Dll)] private static partial nint qpdf_get_error(nint q);
    [LibraryImport(Dll)] private static partial nint qpdf_get_error_full_text(nint q, nint error);
    [LibraryImport(Dll)] private static partial int qpdf_more_warnings(nint q);
    [LibraryImport(Dll)] private static partial nint qpdf_next_warning(nint q);
    [LibraryImport(Dll, StringMarshalling = StringMarshalling.Utf8)] private static partial int qpdf_read(nint q, string filename, string? password);
    [LibraryImport(Dll)] private static partial int qpdf_empty_pdf(nint q);
    [LibraryImport(Dll, StringMarshalling = StringMarshalling.Utf8)] private static partial int qpdf_init_write(nint q, string filename);
    [LibraryImport(Dll)] private static partial int qpdf_write(nint q);
    [LibraryImport(Dll, StringMarshalling = StringMarshalling.Utf8)]
    private static partial void qpdf_set_r6_encryption_parameters2(nint q, string user, string owner, int accessibility, int extract, int assemble, int annotate, int forms, int other, int print, int encryptMetadata);
    [LibraryImport(Dll)] private static partial int qpdf_get_num_pages(nint q);
    [LibraryImport(Dll)] private static partial uint qpdf_get_page_n(nint q, nuint index);
    [LibraryImport(Dll)] private static partial int qpdf_push_inherited_attributes_to_page(nint q);
    [LibraryImport(Dll)] private static partial int qpdf_add_page(nint q, nint from, uint page, int first);
    [LibraryImport(Dll)] private static partial uint qpdf_get_root(nint q);
    [LibraryImport(Dll)] private static partial int qpdf_is_encrypted(nint q);
    [LibraryImport(Dll)] private static partial int qpdf_oh_get_generation(nint q, uint o);
    [LibraryImport(Dll)] private static partial void qpdf_replace_object(nint q, int id, int generation, uint o);
    [LibraryImport(Dll)] private static partial int qpdf_remove_page(nint q, uint page);
    [LibraryImport(Dll)] private static partial void qpdf_set_stream_data_mode(nint q, int mode);
    [LibraryImport(Dll)] private static partial uint qpdf_get_trailer(nint q);
    [LibraryImport(Dll, StringMarshalling = StringMarshalling.Utf8)] private static partial int qpdf_oh_has_key(nint q, uint o, string key);
    [LibraryImport(Dll, StringMarshalling = StringMarshalling.Utf8)] private static partial uint qpdf_oh_get_key(nint q, uint o, string key);
    [LibraryImport(Dll, StringMarshalling = StringMarshalling.Utf8)] private static partial void qpdf_oh_replace_key(nint q, uint o, string key, uint value);
    [LibraryImport(Dll, StringMarshalling = StringMarshalling.Utf8)] private static partial void qpdf_oh_remove_key(nint q, uint o, string key);
    [LibraryImport(Dll)] private static partial int qpdf_oh_is_dictionary(nint q, uint o);
    [LibraryImport(Dll)] private static partial int qpdf_oh_is_array(nint q, uint o);
    [LibraryImport(Dll)] private static partial int qpdf_oh_is_name(nint q, uint o);
    [LibraryImport(Dll)] private static partial int qpdf_oh_is_string(nint q, uint o);
    [LibraryImport(Dll)] private static partial int qpdf_oh_get_array_n_items(nint q, uint o);
    [LibraryImport(Dll)] private static partial uint qpdf_oh_get_array_item(nint q, uint o, int n);
    [LibraryImport(Dll)] private static partial void qpdf_oh_append_item(nint q, uint o, uint item);
    [LibraryImport(Dll)] private static partial long qpdf_oh_get_int_value(nint q, uint o);
    [LibraryImport(Dll)] private static partial nint qpdf_oh_get_name(nint q, uint o);
    [LibraryImport(Dll)] private static partial nint qpdf_oh_get_utf8_value(nint q, uint o);
    [LibraryImport(Dll)] private static partial nint qpdf_oh_unparse_resolved(nint q, uint o);
    [LibraryImport(Dll)] private static partial int qpdf_oh_get_object_id(nint q, uint o);
    [LibraryImport(Dll)] private static partial uint qpdf_oh_new_null(nint q);
    [LibraryImport(Dll)] private static partial uint qpdf_oh_new_integer(nint q, long value);
    [LibraryImport(Dll, StringMarshalling = StringMarshalling.Utf8)] private static partial uint qpdf_oh_new_name(nint q, string value);
    [LibraryImport(Dll, StringMarshalling = StringMarshalling.Utf8)] private static partial uint qpdf_oh_new_unicode_string(nint q, string value);
    [LibraryImport(Dll)] private static partial uint qpdf_oh_new_array(nint q);
    [LibraryImport(Dll)] private static partial uint qpdf_oh_new_dictionary(nint q);
    [LibraryImport(Dll)] private static partial uint qpdf_oh_new_stream(nint q);
    [LibraryImport(Dll, StringMarshalling = StringMarshalling.Utf8)] private static partial uint qpdf_oh_parse(nint q, string source);
    [LibraryImport(Dll)] private static partial uint qpdf_make_indirect_object(nint q, uint o);
    [LibraryImport(Dll)] private static partial uint qpdf_oh_get_dict(nint q, uint o);
    [LibraryImport(Dll)] private static partial void qpdf_oh_replace_stream_data(nint q, uint stream, byte* data, nuint length, uint filter, uint parameters);
    [LibraryImport(Dll)] private static partial int qpdf_oh_get_stream_data(nint q, uint stream, int decodeLevel, int* filtered, byte** buffer, nuint* length);
    [LibraryImport(Dll)] private static partial void qpdf_oh_free_buffer(byte** buffer);
}
