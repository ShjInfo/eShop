using System.Text;

namespace eShop.ClientApp.Services.Pos;

/// <summary>Decodes a single scanner's HID keyboard frames, including Alt+numpad output.</summary>
public sealed class PosScannerKeys
{
    private readonly StringBuilder _text=new();
    private readonly StringBuilder _altDigits=new();
    private bool _alt,_shift,_invalid;
    private long? _last;
    public bool OwnsTextSubmission { get; private set; }

    public void Reset()
    {
        _text.Clear();_altDigits.Clear();_alt=_shift=_invalid=false;_last=null;OwnsTextSubmission=false;
    }

    public void DiscardFrame()
    {var owned=OwnsTextSubmission;Reset();OwnsTextSubmission=owned;}

    public string? Push(int key,bool released,long milliseconds,bool capsLock=false)
    {
        if(_last is { } last && milliseconds-last>1000)
        {
            var interrupted=_text.Length>0||_alt||_invalid;
            Reset();_invalid=interrupted;
        }
        OwnsTextSubmission=true;
        _last=milliseconds;
        if(key is 0x10 or 0xA0 or 0xA1){_shift=!released;return null;}
        if(key is 0x12 or 0xA4 or 0xA5)
        {
            if(!released){if(!_alt)_altDigits.Clear();_alt=true;}
            else if(_alt)
            {
                if(!int.TryParse(_altDigits.ToString(),out var value)||value is <32 or >126)_invalid=true;
                else Append((char)value);
                _alt=false;_altDigits.Clear();
            }
            return null;
        }
        if(released||key==0x90)return null; // NumLock toggles surround some scanner frames.
        if(_alt)
        {
            if(key is >=0x60 and <=0x69 && _altDigits.Length<5)_altDigits.Append((char)('0'+key-0x60));
            else _invalid=true;
            return null;
        }
        if(key==13)
        {
            var result=_invalid||_text.Length==0?null:_text.ToString();Reset();OwnsTextSubmission=true;return result;
        }
        if(key is >=65 and <=90)Append((char)((_shift^capsLock)?key:key+32));
        else if(key is >=48 and <=57)Append(_shift?")!@#$%^&*("[key-48]:(char)key);
        else if(key is >=0x60 and <=0x69)Append((char)('0'+key-0x60));
        else
        {
            var character=key switch
            {
                0x20=>' ',0xBD=>_shift?'_':'-',0xBB=>_shift?'+':'=',
                0xBA=>_shift?':':';',0xBC=>_shift?'<':',',0xBE=>_shift?'>':'.',
                0xBF=>_shift?'?':'/',0xC0=>_shift?'~':'`',0xDB=>_shift?'{':'[',
                0xDC=>_shift?'|':'\\',0xDD=>_shift?'}':']',0xDE=>_shift?'"':'\'',
                _=>'\0'
            };
            if(character=='\0')_invalid=true;else Append(character);
        }
        return null;
    }

    private void Append(char character)
    {
        if(_text.Length>=PosBarcode.MaximumLength)_invalid=true;
        else _text.Append(character);
    }
}
