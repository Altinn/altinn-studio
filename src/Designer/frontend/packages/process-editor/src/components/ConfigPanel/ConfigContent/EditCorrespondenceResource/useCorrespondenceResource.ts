import type Modeling from 'bpmn-js/lib/features/modeling/Modeling';
import type { Moddle } from 'bpmn-js/lib/model/Types';
import { useBpmnContext } from '../../../../contexts/BpmnContext';
import { TaskUtils } from '../../../../utils/taskUtils';
import type { EnvironmentEntry } from '../../EnvironmentConfig';
import {
  fromEnvironmentConfigElements,
  toEnvironmentConfigElements,
} from '../../EnvironmentConfig';

const SIGNATURE_CONFIG_TYPE = 'altinn:SignatureConfig';

export type CorrespondenceResource = {
  entries: EnvironmentEntry<string>[];
  updateEntries: (entries: EnvironmentEntry<string>[]) => void;
};

export const useCorrespondenceResource = (): CorrespondenceResource => {
  const { bpmnDetails, modelerRef } = useBpmnContext();

  const taskExtension = TaskUtils.getTaskExtension(bpmnDetails.element);
  const signatureConfig = taskExtension?.signatureConfig;

  const updateEntries = (entries: EnvironmentEntry<string>[]): void => {
    const modeling: Modeling = modelerRef.current.get('modeling');
    const moddle: Moddle = modelerRef.current.get('moddle');
    const correspondenceResource = toEnvironmentConfigElements(entries, moddle);

    if (signatureConfig) {
      modeling.updateModdleProperties(bpmnDetails.element, signatureConfig, {
        correspondenceResource,
      });
    } else {
      modeling.updateModdleProperties(bpmnDetails.element, taskExtension, {
        signatureConfig: moddle.create(SIGNATURE_CONFIG_TYPE, { correspondenceResource }),
      });
    }
  };

  return {
    entries: fromEnvironmentConfigElements(signatureConfig?.correspondenceResource),
    updateEntries,
  };
};
