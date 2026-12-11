import { useState } from 'react';
import classes from './TextRow.module.css';
import type { TextResourceIdMutation, TextResourceVariable, TextTableRowEntry } from './types';
import type { UpsertTextResourceMutation } from 'app-shared/hooks/mutations/useUpsertTextResourceMutation';
import { CheckmarkIcon, PencilIcon, TrashIcon, XMarkIcon } from '@designer/icons';
import { useTranslation } from 'react-i18next';
import { validateTextId } from './utils';
import { TextEntry } from './TextEntry';
import { Variables } from './Variables';
import { AltinnConfirmDialog } from 'app-shared/components';
import { StudioButton, StudioTable, StudioTextfield } from '@designer/components';

export interface TextRowProps {
  idExists: (newTextId: string, oldTextId: string) => boolean;
  removeEntry: ({ textId }) => void;
  textId: string;
  textRowEntries: TextTableRowEntry[];
  updateEntryId: (data: TextResourceIdMutation) => void;
  upsertTextResource: (data: UpsertTextResourceMutation) => void;
  variables: TextResourceVariable[];
  selectedLanguages: string[];
  showEditButton?: boolean;
  showDeleteButton?: boolean;
}

export const TextRow = ({
  textId,
  textRowEntries,
  upsertTextResource,
  removeEntry,
  updateEntryId,
  idExists,
  variables,
  selectedLanguages,
  showEditButton = true,
  showDeleteButton = true,
}: TextRowProps) => {
  const [textIdValue, setTextIdValue] = useState(textId);
  const [textIdEditOpen, setTextIdEditOpen] = useState(false);
  const [textVariables] = useState(variables);
  const [keyError, setKeyError] = useState('');
  const { t } = useTranslation();
  const [isConfirmDeleteDialogOpen, setIsConfirmDeleteDialogOpen] = useState<boolean>();

  const handleTextIdChange = (newTextId: string): void => {
    const error = validateNewTextId(newTextId);

    setKeyError(error || '');
    setTextIdValue(newTextId);
  };

  const validateNewTextId = (newTextId: string): string | undefined =>
    idExists(newTextId, textId)
      ? t('text_editor.key.error_duplicate')
      : validateTextId(newTextId) && t(validateTextId(newTextId));

  const handleTextIdConfirm = () => {
    if (keyError) return;
    updateEntryId({ oldId: textId, newId: textIdValue });
    setTextIdEditOpen(false);
  };

  const handleTextIdCancel = () => {
    setTextIdValue(textId);
    setKeyError('');
    setTextIdEditOpen(false);
  };

  const handleDeleteClick = () => {
    removeEntry({ textId });
  };

  return (
    <StudioTable.Row>
      <StudioTable.Cell>
        {showDeleteButton && (
          <AltinnConfirmDialog
            open={isConfirmDeleteDialogOpen}
            confirmText={t('schema_editor.textRow-deletion-confirm')}
            onConfirm={handleDeleteClick}
            onClose={() => setIsConfirmDeleteDialogOpen(false)}
            triggerProps={{
              className: classes.deleteButton,
              icon: <TrashIcon title={`Slett ${textId}`} />,
              variant: 'tertiary',
              onClick: () => setIsConfirmDeleteDialogOpen((prevState) => !prevState),
              'aria-label': t('schema_editor.delete'),
              children: t('schema_editor.delete'),
            }}
          >
            <p>{t('schema_editor.textRow-deletion-text')}</p>
          </AltinnConfirmDialog>
        )}
      </StudioTable.Cell>
      {selectedLanguages.map((lang) => {
        let translation = textRowEntries.find((e) => e.lang === lang);
        if (!translation) {
          translation = {
            lang,
            translation: '',
          };
        }
        return (
          <StudioTable.Cell
            key={translation.lang + '-' + textId}
            className={`${classes.textAreaCell} ${classes.cellContent}`}
          >
            <TextEntry
              {...translation}
              upsertTextResource={upsertTextResource}
              textId={textId}
              className={classes.textEntryComponent}
            />
          </StudioTable.Cell>
        );
      })}
      <StudioTable.Cell className={classes.cellContent}>
        <div className={classes.textIdContainer}>
          {textIdEditOpen ? (
            <StudioTextfield
              className={classes.textField}
              value={textIdValue}
              aria-label={t('text_editor.key.edit', { textKey: textIdValue })}
              error={keyError}
              onChange={(e) => handleTextIdChange(e.target.value)}
              data-size='sm'
            />
          ) : (
            <div role='text' aria-readonly className={classes.textId}>
              <span>{textIdValue}</span>
            </div>
          )}
          {showEditButton &&
            (textIdEditOpen ? (
              <>
                <StudioButton
                  aria-label={t('general.save')}
                  icon={<CheckmarkIcon />}
                  variant='tertiary'
                  onClick={handleTextIdConfirm}
                  disabled={!!keyError}
                />
                <StudioButton
                  aria-label={t('general.cancel')}
                  icon={<XMarkIcon />}
                  variant='tertiary'
                  onClick={handleTextIdCancel}
                />
              </>
            ) : (
              <StudioButton
                aria-label={t('text_editor.toggle_edit_mode', { textKey: textIdValue })}
                icon={<PencilIcon />}
                variant='tertiary'
                onClick={() => setTextIdEditOpen(true)}
              />
            ))}
        </div>
      </StudioTable.Cell>
      <StudioTable.Cell>
        <Variables variables={textVariables} />
      </StudioTable.Cell>
    </StudioTable.Row>
  );
};
