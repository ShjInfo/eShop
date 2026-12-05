namespace eShop.StoreCommerce;

public sealed record TranscriptUpload(Guid RequestKey,string Scope,int AuthorizationHours,bool Consent,string Audio);
public sealed record TranscriptIntakePlan(string Title,decimal MinuteRate,int Batches);
public sealed record TranscriptQuotedBatch(int Seconds,decimal Amount,string Terms);
public sealed record TranscriptIntakeState(Guid RequestKey,int AudioSeconds,DateTimeOffset AccessUntil,
    Guid? QuoteKey,decimal? Total,bool Approved,TranscriptQuotedBatch[] Batches,Guid? OrderKey,bool Expired);
public sealed record TranscriptAsset(string Format,string Text);

public static class TranscriptIntake
{
    public const int MaxAudioBytes=2_880_044;
    public const string FormatHint="仅接受 6 分钟以内的 8 kHz、8 位单声道 PCM WAV。实际录音按秒计价。";
    public const string ConsentLabel="我同意本店指定转写人员在授权期内读取这份原录音，到期后停止读取并清理在线副本。";
    public static string Path(int shop,Guid draft)=>$"api/hosted-shops/{shop}/commerce/listing-trials/S22/{draft:D}/recording";
    public static string QuotePath(int shop,Guid quote)=>$"api/hosted-shops/{shop}/commerce/document-quotes/{quote:D}";
    public static string DeliveryPath(int shop,Guid order,Guid line,Guid version)=>
        $"api/hosted-shops/{shop}/commerce/document-orders/{order:D}/lines/{line:D}/deliveries/{version:D}";

    public static async Task<byte[]> ReadAudioAsync(Stream stream,CancellationToken ct)
    {
        using var buffer=new MemoryStream();
        var chunk=new byte[81920];
        int count;
        while((count=await stream.ReadAsync(chunk,ct))>0)
        {
            if(buffer.Length+count>MaxAudioBytes) throw new InvalidDataException(FormatHint);
            buffer.Write(chunk,0,count);
        }
        if(buffer.Length==0) throw new InvalidDataException("请选择需要转写的 WAV 文件。");
        return buffer.ToArray();
    }
}
