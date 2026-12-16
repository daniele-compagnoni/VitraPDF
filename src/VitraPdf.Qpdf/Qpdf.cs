using System.Runtime.InteropServices;
using VitraPdf.Core;

namespace VitraPdf.Qpdf;

public sealed class QpdfException(string message, bool needsPassword = false) : Exception(message)
{
    public bool NeedsPassword { get; } = needsPassword;
}

/// <summary>
/// A thin wrapper over the qpdf C API. Objects are numbered handles belonging to the document.
/// Every call is followed by an error check, because object functions only report failures that way.
/// </summary>
internal sealed unsafe partial class Qpdf : IDisposable
{
    private const string Dll = "qpdf30";
    private const int PasswordError = 4; // qpdf_e_password
    private nint _q;

    private Qpdf()
    {
        _q = qpdf_init();
        qpdf_silence_errors(_q);
        qpdf_set_suppress_warnings(_q, 1);
    }

    public static Qpdf Open(string path, string? password = null)
    {
        var pdf = new Qpdf();
        if ((qpdf_read(pdf._q, path, password) & 2) == 0) return pdf;

        var error = qpdf_get_error(pdf._q);
        bool locked = error != 0 && qpdf_get_error_code(pdf._q, error) == PasswordError;
        var message = error == 0 ? "unknown qpdf error" : Text(qpdf_get_error_full_text(pdf._q, error));
        pdf.Dispose();
        throw new QpdfException(message, locked);
    }

    /// <summary>A document with no pages, to build a new file in.</summary>
    public static Qpdf Empty()
    {
        var pdf = new Qpdf();
        qpdf_empty_pdf(pdf._q);
        pdf.Check();
        return pdf;
    }

    /// <summary>
    /// Whether qpdf had to repair anything so far. Damage is found as objects are read, so ask after
    /// the work, before writing.
    /// </summary>
    public bool HadWarnings()
    {
        bool any = false;
        while (qpdf_more_warnings(_q) != 0)
        {
            qpdf_next_warning(_q);
            any = true;
        }
        return any;
    }

    // Pages
    public int PageCount => Checked(qpdf_get_num_pages(_q));
    public uint Page(int index) => Checked(qpdf_get_page_n(_q, (nuint)index));
    public void PushInheritedAttributes() { qpdf_push_inherited_attributes_to_page(_q); Check(); }
    /// <summary>Adds a page at the end. A page already in the document is added as a copy of itself.</summary>
    public void AddPage(Qpdf from, uint page) { qpdf_add_page(_q, from._q, page, 0); Check(); }
    /// <summary>Brings an indirect object of another document over, with what it refers to.</summary>
    public uint CopyFrom(Qpdf from, uint o) => Checked(qpdf_oh_copy_foreign_object(_q, from._q, o));
    public void RemovePage(uint page) { qpdf_remove_page(_q, page); Check(); }

    /// <summary>Turns every remaining reference to an object into null, so its content is not written.</summary>
    public void Erase(uint o) { qpdf_replace_object(_q, Id(o), Checked(qpdf_oh_get_generation(_q, o)), qpdf_oh_new_null(_q)); Check(); }

    // Objects
    public uint Root => Checked(qpdf_get_root(_q));
    public uint Trailer => Checked(qpdf_get_trailer(_q));
    public bool Has(uint dictionary, string key) => IsDictionary(dictionary) && Checked(qpdf_oh_has_key(_q, dictionary, key)) != 0;
    public uint Get(uint dictionary, string key) => Checked(qpdf_oh_get_key(_q, dictionary, key));
    public void Set(uint dictionary, string key, uint value) { qpdf_oh_replace_key(_q, dictionary, key, value); Check(); }
    public void Remove(uint dictionary, string key) { qpdf_oh_remove_key(_q, dictionary, key); Check(); }

    public IReadOnlyList<string> Keys(uint dictionary)
    {
        var keys = new List<string>();
        if (!IsDictionary(dictionary)) return keys;
        qpdf_oh_begin_dict_key_iter(_q, dictionary);
        while (qpdf_oh_dict_more_keys(_q) != 0) keys.Add(Text(qpdf_oh_dict_next_key(_q)));
        Check();
        return keys;
    }

    public bool IsDictionary(uint o) => Checked(qpdf_oh_is_dictionary(_q, o)) != 0;
    public bool IsArray(uint o) => Checked(qpdf_oh_is_array(_q, o)) != 0;
    public bool IsName(uint o) => Checked(qpdf_oh_is_name(_q, o)) != 0;
    public bool IsString(uint o) => Checked(qpdf_oh_is_string(_q, o)) != 0;
    public bool IsInteger(uint o) => Checked(qpdf_oh_is_integer(_q, o)) != 0;
    public bool IsIndirect(uint o) => Checked(qpdf_oh_is_indirect(_q, o)) != 0;
    public int Count(uint array) => IsArray(array) ? Checked(qpdf_oh_get_array_n_items(_q, array)) : 0;
    public uint Item(uint array, int index) => Checked(qpdf_oh_get_array_item(_q, array, index));
    public void Append(uint array, uint item) { qpdf_oh_append_item(_q, array, item); Check(); }
    public long Int(uint o) => IsInteger(o) ? Checked(qpdf_oh_get_int_value(_q, o)) : 0;
    public bool IsNumber(uint o) => Checked(qpdf_oh_is_number(_q, o)) != 0;
    public float Number(uint o) => IsNumber(o) ? (float)Checked(qpdf_oh_get_numeric_value(_q, o)) : 0;
    public string Name(uint o) => IsName(o) ? Text(qpdf_oh_get_name(_q, o)) : "";
    public string Utf8(uint o) => IsString(o) ? Text(qpdf_oh_get_utf8_value(_q, o)) : "";
    public string Unparse(uint o) => Text(qpdf_oh_unparse_resolved(_q, o));
    /// <summary>A string's bytes as they are, with no decoding of text.</summary>
    public byte[] Bytes(uint o)
    {
        if (!IsString(o)) return [];
        nuint length = 0;
        var pointer = qpdf_oh_get_binary_string_value(_q, o, &length);
        Check();
        return new ReadOnlySpan<byte>((void*)pointer, checked((int)length)).ToArray();
    }
    public int Generation(uint o) => Checked(qpdf_oh_get_generation(_q, o));
    /// <summary>The object's number, or 0 for one written inline.</summary>
    public int Id(uint o) => Checked(qpdf_oh_get_object_id(_q, o));
    public uint NewInt(long value) => qpdf_oh_new_integer(_q, value);
    public uint NewName(string value) => qpdf_oh_new_name(_q, value);
    public uint NewText(string value) => qpdf_oh_new_unicode_string(_q, value);
    public uint NewArray() => qpdf_oh_new_array(_q);
    public uint NewDictionary() => qpdf_oh_new_dictionary(_q);
    public uint Parse(string source) => Checked(qpdf_oh_parse(_q, source));
    public uint Indirect(uint o) => Checked(qpdf_make_indirect_object(_q, o));

    /// <summary>A new dictionary with the same entries; what they refer to is shared, not copied.</summary>
    public uint Copy(uint dictionary)
    {
        var copy = NewDictionary();
        foreach (var key in Keys(dictionary)) Set(copy, key, Get(dictionary, key));
        return copy;
    }

    // The file as a whole
    public string Version => Text(qpdf_get_pdf_version(_q));
    public bool IsLinearized => qpdf_is_linearized(_q) != 0;
    public bool IsEncrypted => qpdf_is_encrypted(_q) != 0;
    public bool AllowsPrint => qpdf_allow_print_high_res(_q) != 0;
    public bool AllowsCopy => qpdf_allow_extract_all(_q) != 0;
    public bool AllowsModify => qpdf_allow_modify_other(_q) != 0;
    public bool AllowsAssembly => qpdf_allow_modify_assembly(_q) != 0;
    public bool AllowsComments => qpdf_allow_modify_annotation(_q) != 0;
    public bool AllowsForms => qpdf_allow_modify_form(_q) != 0;

    // Streams
    public uint NewStream(byte[] data)
    {
        var stream = Checked(qpdf_oh_new_stream(_q));
        fixed (byte* bytes = data)
            qpdf_oh_replace_stream_data(_q, stream, bytes, (nuint)data.Length, qpdf_oh_new_null(_q), qpdf_oh_new_null(_q));
        Check();
        return stream;
    }

    /// <summary>A stream of data that is already deflated.</summary>
    public uint NewFlateStream(byte[] deflated)
    {
        var stream = Checked(qpdf_oh_new_stream(_q));
        fixed (byte* bytes = deflated)
            qpdf_oh_replace_stream_data(_q, stream, bytes, (nuint)deflated.Length, NewName("/FlateDecode"), qpdf_oh_new_null(_q));
        Check();
        return stream;
    }

    public uint StreamDictionary(uint stream) => Checked(qpdf_oh_get_dict(_q, stream));
    public bool IsStream(uint o) => Checked(qpdf_oh_is_stream(_q, o)) != 0;

    /// <summary>A stream's content, decompressed where that loses nothing.</summary>
    public byte[] StreamData(uint stream)
    {
        byte* buffer = null;
        nuint length = 0;
        int filtered = 0;
        qpdf_oh_get_stream_data(_q, stream, 1 /* qpdf_dl_generalized */, &filtered, &buffer, &length);
        Check();
        try
        {
            return new ReadOnlySpan<byte>(buffer, checked((int)length)).ToArray();
        }
        finally
        {
            qpdf_oh_free_buffer(&buffer);
        }
    }

    /// <summary>A stream's bytes exactly as they are stored.</summary>
    public byte[] RawStreamData(uint stream)
    {
        byte* buffer = null;
        nuint length = 0;
        int filtered = 0;
        qpdf_oh_get_stream_data(_q, stream, 0 /* qpdf_dl_none */, &filtered, &buffer, &length);
        Check();
        try
        {
            return new ReadOnlySpan<byte>(buffer, checked((int)length)).ToArray();
        }
        finally
        {
            qpdf_oh_free_buffer(&buffer);
        }
    }

    public void ReplaceStreamData(uint stream, byte[] data, string filter)
    {
        fixed (byte* bytes = data)
            qpdf_oh_replace_stream_data(_q, stream, bytes, (nuint)data.Length, NewName(filter), qpdf_oh_new_null(_q));
        Check();
    }

    /// <param name="change">New protection, or none to remove it. Null leaves it as it was.</param>
    /// <param name="compact">Pack objects together and compress what is not compressed yet.</param>
    public void Save(string path, SecurityChange? change, bool preserveStreams = true, bool compact = false)
    {
        qpdf_init_write(_q, path);
        Check();
        if (change is { Remove: true }) qpdf_set_preserve_encryption(_q, 0);
        else if (change is not null)
            qpdf_set_r6_encryption_parameters2(_q, change.UserPassword, change.OwnerPassword,
                1 /* screen readers always */, change.Copy ? 1 : 0, change.Assemble ? 1 : 0, change.Comment ? 1 : 0,
                change.FillForms ? 1 : 0, change.Modify ? 1 : 0, change.Print ? 0 : 2 /* qpdf_r3p_none */, 1);
        // Leaves streams as they are, so XMP metadata stays readable by simple tools.
        if (compact)
        {
            qpdf_set_object_stream_mode(_q, 2 /* qpdf_o_generate */);
            qpdf_set_compress_streams(_q, 1);
            qpdf_set_decode_level(_q, 1 /* qpdf_dl_generalized */);
        }
        else if (preserveStreams) qpdf_set_stream_data_mode(_q, 1);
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
        if (qpdf_has_error(_q) == 0) return;
        var error = qpdf_get_error(_q);
        throw new QpdfException(error == 0 ? "unknown qpdf error" : Text(qpdf_get_error_full_text(_q, error)));
    }

    private static string Text(nint pointer) => Marshal.PtrToStringUTF8(pointer) ?? "";

    [LibraryImport(Dll)] private static partial nint qpdf_init();
    [LibraryImport(Dll)] private static partial nint qpdf_get_pdf_version(nint q);
    [LibraryImport(Dll)] private static partial int qpdf_is_linearized(nint q);
    [LibraryImport(Dll)] private static partial int qpdf_is_encrypted(nint q);
    [LibraryImport(Dll)] private static partial int qpdf_allow_print_high_res(nint q);
    [LibraryImport(Dll)] private static partial int qpdf_allow_extract_all(nint q);
    [LibraryImport(Dll)] private static partial int qpdf_allow_modify_other(nint q);
    [LibraryImport(Dll)] private static partial int qpdf_allow_modify_assembly(nint q);
    [LibraryImport(Dll)] private static partial int qpdf_allow_modify_annotation(nint q);
    [LibraryImport(Dll)] private static partial int qpdf_allow_modify_form(nint q);
    [LibraryImport(Dll)] private static partial void qpdf_set_preserve_encryption(nint q, int value);
    [LibraryImport(Dll, StringMarshalling = StringMarshalling.Utf8)] private static partial void qpdf_set_r6_encryption_parameters2(nint q,
        string user, string owner, int accessibility, int extract, int assemble, int annotate, int forms, int other, int print, int encryptMetadata);
    [LibraryImport(Dll)] private static partial uint qpdf_oh_new_stream(nint q);
    [LibraryImport(Dll)] private static partial void qpdf_oh_replace_stream_data(nint q, uint stream, byte* data, nuint length, uint filter, uint parameters);
    [LibraryImport(Dll)] private static partial int qpdf_oh_get_stream_data(nint q, uint stream, int decodeLevel, int* filtered, byte** buffer, nuint* length);
    [LibraryImport(Dll)] private static partial void qpdf_oh_free_buffer(byte** buffer);
    [LibraryImport(Dll)] private static partial uint qpdf_oh_get_dict(nint q, uint o);
    [LibraryImport(Dll)] private static partial int qpdf_oh_is_stream(nint q, uint o);
    [LibraryImport(Dll)] private static partial int qpdf_oh_is_number(nint q, uint o);
    [LibraryImport(Dll)] private static partial double qpdf_oh_get_numeric_value(nint q, uint o);
    [LibraryImport(Dll)] private static partial uint qpdf_oh_copy_foreign_object(nint q, nint other, uint o);
    [LibraryImport(Dll)] private static partial void qpdf_cleanup(ref nint q);
    [LibraryImport(Dll)] private static partial void qpdf_silence_errors(nint q);
    [LibraryImport(Dll)] private static partial void qpdf_set_suppress_warnings(nint q, int value);
    [LibraryImport(Dll)] private static partial int qpdf_has_error(nint q);
    [LibraryImport(Dll)] private static partial nint qpdf_get_error(nint q);
    [LibraryImport(Dll)] private static partial int qpdf_get_error_code(nint q, nint error);
    [LibraryImport(Dll)] private static partial nint qpdf_get_error_full_text(nint q, nint error);
    [LibraryImport(Dll)] private static partial int qpdf_more_warnings(nint q);
    [LibraryImport(Dll)] private static partial nint qpdf_next_warning(nint q);
    [LibraryImport(Dll, StringMarshalling = StringMarshalling.Utf8)] private static partial int qpdf_read(nint q, string filename, string? password);
    [LibraryImport(Dll)] private static partial int qpdf_empty_pdf(nint q);
    [LibraryImport(Dll, StringMarshalling = StringMarshalling.Utf8)] private static partial int qpdf_init_write(nint q, string filename);
    [LibraryImport(Dll)] private static partial int qpdf_write(nint q);
    [LibraryImport(Dll)] private static partial int qpdf_get_num_pages(nint q);
    [LibraryImport(Dll)] private static partial uint qpdf_get_page_n(nint q, nuint index);
    [LibraryImport(Dll)] private static partial int qpdf_push_inherited_attributes_to_page(nint q);
    [LibraryImport(Dll)] private static partial int qpdf_add_page(nint q, nint from, uint page, int first);
    [LibraryImport(Dll)] private static partial int qpdf_remove_page(nint q, uint page);
    [LibraryImport(Dll)] private static partial uint qpdf_get_root(nint q);
    [LibraryImport(Dll)] private static partial uint qpdf_get_trailer(nint q);
    [LibraryImport(Dll)] private static partial void qpdf_set_stream_data_mode(nint q, int mode);
    [LibraryImport(Dll)] private static partial void qpdf_set_object_stream_mode(nint q, int mode);
    [LibraryImport(Dll)] private static partial void qpdf_set_compress_streams(nint q, int value);
    [LibraryImport(Dll)] private static partial void qpdf_set_decode_level(nint q, int level);
    [LibraryImport(Dll)] private static partial int qpdf_oh_get_generation(nint q, uint o);
    [LibraryImport(Dll)] private static partial void qpdf_replace_object(nint q, int id, int generation, uint o);
    [LibraryImport(Dll, StringMarshalling = StringMarshalling.Utf8)] private static partial int qpdf_oh_has_key(nint q, uint o, string key);
    [LibraryImport(Dll, StringMarshalling = StringMarshalling.Utf8)] private static partial uint qpdf_oh_get_key(nint q, uint o, string key);
    [LibraryImport(Dll, StringMarshalling = StringMarshalling.Utf8)] private static partial void qpdf_oh_replace_key(nint q, uint o, string key, uint value);
    [LibraryImport(Dll, StringMarshalling = StringMarshalling.Utf8)] private static partial void qpdf_oh_remove_key(nint q, uint o, string key);
    [LibraryImport(Dll)] private static partial void qpdf_oh_begin_dict_key_iter(nint q, uint o);
    [LibraryImport(Dll)] private static partial int qpdf_oh_dict_more_keys(nint q);
    [LibraryImport(Dll)] private static partial nint qpdf_oh_dict_next_key(nint q);
    [LibraryImport(Dll)] private static partial int qpdf_oh_is_dictionary(nint q, uint o);
    [LibraryImport(Dll)] private static partial int qpdf_oh_is_array(nint q, uint o);
    [LibraryImport(Dll)] private static partial int qpdf_oh_is_name(nint q, uint o);
    [LibraryImport(Dll)] private static partial int qpdf_oh_is_string(nint q, uint o);
    [LibraryImport(Dll)] private static partial int qpdf_oh_is_integer(nint q, uint o);
    [LibraryImport(Dll)] private static partial int qpdf_oh_is_indirect(nint q, uint o);
    [LibraryImport(Dll)] private static partial int qpdf_oh_get_array_n_items(nint q, uint o);
    [LibraryImport(Dll)] private static partial uint qpdf_oh_get_array_item(nint q, uint o, int n);
    [LibraryImport(Dll)] private static partial void qpdf_oh_append_item(nint q, uint o, uint item);
    [LibraryImport(Dll)] private static partial long qpdf_oh_get_int_value(nint q, uint o);
    [LibraryImport(Dll)] private static partial nint qpdf_oh_get_name(nint q, uint o);
    [LibraryImport(Dll)] private static partial nint qpdf_oh_get_utf8_value(nint q, uint o);
    [LibraryImport(Dll)] private static partial nint qpdf_oh_get_binary_string_value(nint q, uint o, nuint* length);
    [LibraryImport(Dll)] private static partial nint qpdf_oh_unparse_resolved(nint q, uint o);
    [LibraryImport(Dll)] private static partial int qpdf_oh_get_object_id(nint q, uint o);
    [LibraryImport(Dll)] private static partial uint qpdf_oh_new_null(nint q);
    [LibraryImport(Dll)] private static partial uint qpdf_oh_new_integer(nint q, long value);
    [LibraryImport(Dll, StringMarshalling = StringMarshalling.Utf8)] private static partial uint qpdf_oh_new_name(nint q, string value);
    [LibraryImport(Dll, StringMarshalling = StringMarshalling.Utf8)] private static partial uint qpdf_oh_new_unicode_string(nint q, string value);
    [LibraryImport(Dll)] private static partial uint qpdf_oh_new_array(nint q);
    [LibraryImport(Dll)] private static partial uint qpdf_oh_new_dictionary(nint q);
    [LibraryImport(Dll, StringMarshalling = StringMarshalling.Utf8)] private static partial uint qpdf_oh_parse(nint q, string source);
    [LibraryImport(Dll)] private static partial uint qpdf_make_indirect_object(nint q, uint o);
}
