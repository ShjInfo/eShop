using System.Buffers.Binary;
using Dapper;
using eShop.Shop.API;
using Npgsql;

namespace eShop.PlatformAdmin.API;

public sealed partial class HostedShopCommerce
{
    private const int TranscriptSampleRate=8000;
    private const int TranscriptHeaderSize=44;
    private const int TranscriptBytesPerMinute=60*TranscriptSampleRate;
    private const int TranscriptMaxMinutes=6;

    private static (byte[] Bytes,int Seconds) TranscriptAudio(DocumentFileInput? file)
    {
        // Keep the accepted encoding deliberately narrow and derive duration from validated PCM samples.
        const int maxBase64Length=(TranscriptMaxMinutes*TranscriptBytesPerMinute+TranscriptHeaderSize+2)/3*4;
        if(file?.Format=="audio/wav" && file.Text is {Length:<=maxBase64Length})
        {
            var buffer=new byte[file.Text.Length/4*3];
            if(Convert.TryFromBase64String(file.Text,buffer,out var length) && length>TranscriptHeaderSize)
            {
                var audio=buffer.AsSpan(0,length);
                var dataLength=BinaryPrimitives.ReadInt32LittleEndian(audio[40..]);
                if(audio[..4].SequenceEqual("RIFF"u8) && BinaryPrimitives.ReadInt32LittleEndian(audio[4..])==length-8
                    && audio[8..16].SequenceEqual("WAVEfmt "u8)
                    && BinaryPrimitives.ReadInt32LittleEndian(audio[16..])==16
                    && BinaryPrimitives.ReadInt16LittleEndian(audio[20..])==1 // PCM
                    && BinaryPrimitives.ReadInt16LittleEndian(audio[22..])==1 // Mono
                    && BinaryPrimitives.ReadInt32LittleEndian(audio[24..])==TranscriptSampleRate
                    && BinaryPrimitives.ReadInt32LittleEndian(audio[28..])==TranscriptSampleRate // One byte per sample
                    && BinaryPrimitives.ReadInt16LittleEndian(audio[32..])==1
                    && BinaryPrimitives.ReadInt16LittleEndian(audio[34..])==8
                    && audio[36..40].SequenceEqual("data"u8)
                    && dataLength is >0 and <=TranscriptMaxMinutes*TranscriptBytesPerMinute
                    && length==TranscriptHeaderSize+dataLength+(dataLength&1))
                    return (audio.ToArray(),(dataLength+TranscriptSampleRate-1)/TranscriptSampleRate);
            }
        }
        throw new ShopRegistrationException("请上传不超过 6 分钟的 8 kHz、8 位单声道 PCM WAV 文件。",400);
    }

    private static string TranscriptDuration(int units,bool bySecond) =>
        bySecond ? $"{units/60:00}:{units%60:00}（{units} 秒）" : $"{units} 分钟";

    public static Task<int> PurgeExpiredTranscriptSourcesAsync(NpgsqlConnection db,DateTimeOffset now,CancellationToken ct) =>
        db.ExecuteAsync(new CommandDefinition("""
            WITH expired AS (
                SELECT RequestKey FROM dbo.DocumentServiceRequest
                WHERE Category='S22' AND SourcePurgedAt IS NULL AND AccessUntil<=@now
                ORDER BY AccessUntil,RequestKey LIMIT 32 FOR UPDATE SKIP LOCKED
            )
            UPDATE dbo.DocumentServiceRequest r SET SourceData=NULL,SourcePurgedAt=@now
            FROM expired e WHERE r.RequestKey=e.RequestKey
            """,new{now=now.UtcDateTime},cancellationToken:ct));
}
