namespace Jay.FileIO
{
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Threading.Tasks;
using CsvHelper;
using CsvHelper.Configuration;
using UnityEngine;
#if UNITY_WEBGL && !UNITY_EDITOR
using Cysharp.Threading.Tasks;
using UnityEngine.Networking;
#endif

public static class TSVReader
{
    private static readonly CsvConfiguration TsvConfig = new CsvConfiguration(CultureInfo.InvariantCulture)
    {
        Delimiter = "\t",
        Mode = CsvMode.NoEscape,
        HasHeaderRecord = true,
        MissingFieldFound = null,
        HeaderValidated = null,
        // 프로퍼티뿐 아니라 public 필드도 헤더에 매핑한다. (가산적 설정이라 기존 프로퍼티 기반 DTO도 그대로 동작)
        MemberTypes = MemberTypes.Properties | MemberTypes.Fields,
    };

    /// <summary>
    /// Application.persistentDataPath/Table 폴더에서 주어진 테이블 이름의 TSV 파일을 읽어 List<T>로 반환합니다.
    /// </summary>
    /// <typeparam name="T"> 매핑할 클래스 타입 (public getter/setter 필수)</typeparam>
    /// <param name="tableName"> 파일 이름 (확장자 제외)</param>
    /// <returns> 파싱된 데이터 리스트</returns>
    public static async Task<List<T>> ReadTableAsync<T>(string tableName, bool isStreamingAssetPath = false)
    {
        string basePath = isStreamingAssetPath ? Application.streamingAssetsPath : Application.persistentDataPath;
        string folderPath = Path.Combine(basePath, "Table");
        string filePath = Path.Combine(folderPath, tableName + ".tsv");

#if UNITY_WEBGL && !UNITY_EDITOR
        // WebGL에서는 streamingAssetsPath가 URL이라 File API로 읽을 수 없다. 웹 요청으로 받는다.
        if (isStreamingAssetPath)
        {
            string text = await DownloadTextAsync(filePath);
            if (text == null)
            {
                return null;
            }

            return await ParseAsync<T>(new StringReader(text), tableName);
        }
#endif

        if (File.Exists(filePath) == false)
        {
            Debug.LogError($"[TableLoader] 파일이 존재하지 않습니다: {filePath}");
            return null;
        }

        return await ParseAsync<T>(new StreamReader(filePath), tableName);
    }

    private static async Task<List<T>> ParseAsync<T>(TextReader source, string tableName)
    {
        try
        {
            using var reader = source;
            using var csv = new CsvReader(reader, TsvConfig);

            var records = new List<T>();
            await foreach (var record in csv.GetRecordsAsync<T>())
            {
                records.Add(record);
            }

            return records;
        }
        catch (Exception ex)
        {
            Debug.LogError($"[TableReader] {tableName}.tsv 로딩 실패: {ex.Message}");
            return null;
        }
    }

#if UNITY_WEBGL && !UNITY_EDITOR
    private static async UniTask<string> DownloadTextAsync(string url)
    {
        using UnityWebRequest request = UnityWebRequest.Get(url);
        try
        {
            await request.SendWebRequest();
        }
        catch (UnityWebRequestException)
        {
            // 실패 내용은 아래 result 검사에서 남긴다.
        }

        if (request.result != UnityWebRequest.Result.Success)
        {
            Debug.LogError($"[TableLoader] 파일을 받지 못했습니다: {url} ({request.error})");
            return null;
        }

        return request.downloadHandler.text;
    }
#endif

    public static List<T> ReadTable<T>(string filePath)
    {
        if (File.Exists(filePath) == false)
        {
            Debug.LogError($"[TableReader] 파일이 존재하지 않습니다: {filePath}");
            return null;
        }

        try
        {
            using var reader = new StreamReader(filePath);
            using var csv = new CsvReader(reader, TsvConfig);

            var records = new List<T>();
            
            foreach (var record in csv.GetRecords<T>())
            {
                records.Add(record);
            }

            return records;
        }
        catch (Exception ex)
        {
            Debug.LogError($"[TableLoader] {filePath} 로딩 실패: {ex.Message}");
            return null;
        }
    }
}
}
