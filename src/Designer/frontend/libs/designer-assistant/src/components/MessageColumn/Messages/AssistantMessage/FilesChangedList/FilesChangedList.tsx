import type { ReactElement } from 'react';
import { ReferenceList } from '../ReferenceList';
import classes from './FilesChangedList.module.css';

export type FilesChangedListProps = {
  filePaths: string[];
  label: string;
};

export function FilesChangedList({ filePaths, label }: FilesChangedListProps): ReactElement {
  return (
    <ReferenceList label={label}>
      {filePaths.map((filePath) => {
        const parts = filePath.split('/');
        const fileName = parts.pop() ?? filePath;
        const directory = parts.join('/');

        return (
          <li key={filePath}>
            {directory && <span className={classes.directory}>{directory}/</span>}
            {fileName}
          </li>
        );
      })}
    </ReferenceList>
  );
}
