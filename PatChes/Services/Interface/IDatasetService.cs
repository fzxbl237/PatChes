using System.Collections.Generic;
using System.Threading.Tasks;
using PatChes.Models;
using PatChes.Models.Dto;
using SqlSugar;
namespace PatChes.Services.Interface;

public interface IDatasetService
{
    Task<List<DatasetDto>> GetAllDatasetsAsync();
    Task<List<Dataset>> GetAllDatasetsWithoutErrorAsync();
    Task<List<string?>> GetDatasetNamesAsync();
    Task<List<string?>> GetAvailableDatasetNamesAsync();
    Task<List<Dataset>> GetStandardDatasetsAsync();
    Task<List<Dataset>> GetAvailableSettingDatasetsAsync();
    Task<List<Dataset>> GetSettingDatasetsWithVariablesByNamesAsync(IReadOnlyList<string> names);
    Task<Dataset?> GetSettingDatasetWithVariablesByNameAsync(string datasetName);
    Task<Dataset?> GetDatasetByName(string? datasetName);
    Task<Dataset?> GetStandardSdtmDatasetByNameAsync(string? datasetName);
    Task<List<DatasetDto>> GetAllDatasetDtosWithoutErrorAsync();
    Task<DatasetDto> InsertDatasetAsync(DatasetDto datasetDto);
    
    Task<bool> InsertDatasetsAsync(List<Dataset> datasets, ISqlSugarClient? projectDb = null);
    
    Task<int> UpdateDatasetAsync(DatasetDto datasetDto);
    Task<int> SaveDatasetsAsync(IReadOnlyList<DatasetDto> datasetDtos);
    Task<bool> DeleteDatasetAsync(DatasetDto datasetDto);
    
    Task<bool> DeleteDatasetsByProjectIdAsync(int projectId, ISqlSugarClient? projectDb = null);
    
    Task InsertDatasetsWithVariablesAsync(IReadOnlyList<Dataset> datasets);
}