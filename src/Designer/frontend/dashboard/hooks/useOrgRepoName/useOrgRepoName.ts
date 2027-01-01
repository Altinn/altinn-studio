import { RepositoryType } from 'app-shared/types/global';
import { getSharedRepositoryName } from 'app-shared/utils/repository';
import { SelectedContextType } from '../../enums/SelectedContextType';
import { useSelectedContext } from '../useSelectedContext';

export function useOrgRepoName(): string | null {
  const selectedContext = useSelectedContext();

  if (selectedContext !== SelectedContextType.All && selectedContext !== SelectedContextType.Self) {
    return getSharedRepositoryName(selectedContext, RepositoryType.OrgLibrary);
  }
  return null;
}
